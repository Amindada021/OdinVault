using Cronos;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using OdinVault.Agent;
using OdinVault.Core;
using OdinVault.Database.SqlServer;
using OdinVault.Persistence;
using OdinVault.Storage.GoogleDrive;
using OdinVault.Storage.Local;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseWindowsService(options => options.ServiceName = "OdinVault Agent");

string ResolvePath(string? configured, string fallback)
{
    var value = string.IsNullOrWhiteSpace(configured) ? fallback : configured;
    return Path.IsPathRooted(value)
        ? Path.GetFullPath(value)
        : Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, value));
}

var dataDirectory = ResolvePath(
    builder.Configuration["OdinVault:DataDirectory"],
    OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OdinVault")
        : "data");
var storageDirectory = ResolvePath(builder.Configuration["OdinVault:StorageDirectory"], Path.Combine(dataDirectory, "storage"));
var replicaDirectory = ResolvePath(builder.Configuration["OdinVault:ReplicaDirectory"], Path.Combine(dataDirectory, "replicas"));
Directory.CreateDirectory(dataDirectory);
Directory.CreateDirectory(storageDirectory);
Directory.CreateDirectory(replicaDirectory);
Directory.CreateDirectory(Path.Combine(dataDirectory, "keys"));

var agentApiKey = AgentApiKeyFactory.LoadOrCreate(
    dataDirectory,
    builder.Configuration["OdinVault:ApiKey"] ?? Environment.GetEnvironmentVariable("ODINVAULT_API_KEY"));

var googleDriveOptions = new GoogleDriveOAuthOptions(
    builder.Configuration["OdinVault:GoogleDrive:ClientId"] ?? Environment.GetEnvironmentVariable("ODINVAULT_GOOGLE_CLIENT_ID") ?? string.Empty,
    builder.Configuration["OdinVault:GoogleDrive:ClientSecret"] ?? Environment.GetEnvironmentVariable("ODINVAULT_GOOGLE_CLIENT_SECRET") ?? string.Empty);

builder.Services.AddSingleton(agentApiKey);
builder.Services.AddSingleton(new AgentPaths(dataDirectory, storageDirectory, replicaDirectory));
builder.Services.AddSingleton(new ReplicaSettings(dataDirectory, replicaDirectory));
builder.Services.AddSingleton(googleDriveOptions);
builder.Services.AddSingleton<GoogleDriveOAuthService>();
builder.Services.AddSingleton<GoogleDrivePairingStateStore>();
builder.Services.AddHttpClient("OdinVaultReplica", client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddOpenApi();
builder.Services.AddDbContext<OdinVaultDbContext>(options =>
    options.UseSqlite($"Data Source={Path.Combine(dataDirectory, "odinvault.db")}"));

builder.Services
    .AddDataProtection()
    .SetApplicationName("OdinVault")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "keys")));

builder.Services.AddScoped<ISecretProtector, SecretProtector>();
builder.Services.AddScoped<IBackupJobStore, SqliteBackupJobStore>();
builder.Services.AddScoped<SqlServerDiscoveryService>();
builder.Services.AddScoped<SqlServerRestoreService>();
builder.Services.AddScoped<IDatabaseBackupProvider, SqlServerBackupProvider>();
builder.Services.AddSingleton<IBackupStorageProvider>(_ => new LocalBackupStorage(storageDirectory));
builder.Services.AddSingleton<BackupExecutionCoordinator>();
builder.Services.AddScoped<StorageReplicationService>();
builder.Services.AddScoped<BackupOrchestrator>();
builder.Services.AddScoped<BackupJobRecoveryService>();
builder.Services.AddScoped<RestoreOrchestrator>();
builder.Services.AddScoped<AgentHealthService>();
builder.Services.AddHostedService<BackupScheduler>();
builder.Services.AddHostedService<ReplicationRetryWorker>();
builder.Services.AddSingleton<BackupJobs>();
builder.Services.AddHostedService<BackupJobs>(sp => sp.GetRequiredService<BackupJobs>());

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<OdinVaultDbContext>();
    await SqliteMigrationBootstrapper.PrepareAsync(db);
    await db.Database.MigrateAsync();

    var recovery = scope.ServiceProvider.GetRequiredService<BackupJobRecoveryService>();
    await recovery.RecoverAsync();
}

app.Logger.LogInformation(
    "OdinVault Agent started. Data: {DataDirectory}; Local storage: {StorageDirectory}; Replica storage: {ReplicaDirectory}; API key file: {ApiKeyPath}; Google Drive OAuth configured: {GoogleConfigured}",
    dataDirectory,
    storageDirectory,
    replicaDirectory,
    Path.Combine(dataDirectory, "agent-api-key.txt"),
    !string.IsNullOrWhiteSpace(googleDriveOptions.ClientId) && !string.IsNullOrWhiteSpace(googleDriveOptions.ClientSecret));

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.UseMiddleware<RequestCorrelationMiddleware>();
app.UseMiddleware<AgentApiKeyMiddleware>();

app.MapGet("/api/health", async (AgentHealthService health, CancellationToken ct) =>
{
    var snapshot = await health.CheckAsync(ct);
    var payload = new
    {
        service = "OdinVault.Agent",
        snapshot.Status,
        snapshot.ProtectionStatus,
        snapshot.Utc,
        components = new
        {
            sqlite = snapshot.SqliteAvailable ? "healthy" : "unhealthy",
            snapshot.EnabledDatabases,
            snapshot.QueuedJobs,
            snapshot.RunningJobs,
            snapshot.StaleRunningJobs,
            snapshot.FailedJobsLast24Hours,
            snapshot.FailedReplicasDue,
            snapshot.DatabasesWithoutSuccessfulBackup,
            snapshot.StorageFreeBytes,
            snapshot.ReplicaFreeBytes
        }
    };

    return snapshot.Status == "unhealthy"
        ? Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable)
        : Results.Ok(payload);
});

app.MapPost("/api/sql-server/discover", async (
    DiscoverSqlServerRequest request,
    SqlServerDiscoveryService discovery,
    OdinVaultDbContext db,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.Host))
        return Results.BadRequest(new { message = "host is required." });

    try
    {
        var discovered = await discovery.DiscoverAsync(
            request.Host,
            request.Port,
            request.Username,
            request.Password,
            request.TrustServerCertificate,
            ct);

        var registered = await db.DatabaseEndpoints
            .Where(x => x.Engine == DatabaseEngine.SqlServer && x.Host == request.Host.Trim())
            .Select(x => x.DatabaseName)
            .ToListAsync(ct);

        var registeredNames = registered.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = discovered.Select(x => new
        {
            x.Name,
            x.DatabaseId,
            x.State,
            x.RecoveryModel,
            x.IsSystem,
            x.HasAccess,
            isRegistered = registeredNames.Contains(x.Name),
            canBackup = !x.IsSystem && x.HasAccess && string.Equals(x.State, "ONLINE", StringComparison.OrdinalIgnoreCase)
        });

        return Results.Ok(result);
    }
    catch (Exception ex)
    {
        return Results.BadRequest(new { message = ex.Message });
    }
});

app.MapGet("/api/databases", async (OdinVaultDbContext db, CancellationToken ct) =>
{
    var endpoints = await db.DatabaseEndpoints.OrderBy(x => x.Name).ToListAsync(ct);
    var policies = await db.BackupPolicies.ToDictionaryAsync(x => x.DatabaseEndpointId, ct);
    var items = endpoints.Select(x =>
    {
        policies.TryGetValue(x.Id, out var policy);
        return ToDatabaseResponse(x, policy);
    });
    return Results.Ok(items);
});

app.MapGet("/api/databases/{id:guid}", async (Guid id, OdinVaultDbContext db, CancellationToken ct) =>
{
    var endpoint = await db.DatabaseEndpoints.FirstOrDefaultAsync(x => x.Id == id, ct);
    if (endpoint is null)
        return Results.NotFound(new { message = "Database endpoint was not found." });
    var policy = await db.BackupPolicies.FirstOrDefaultAsync(x => x.DatabaseEndpointId == id, ct);
    return Results.Ok(ToDatabaseResponse(endpoint, policy));
});

app.MapPost("/api/databases", async (CreateDatabaseRequest request, OdinVaultDbContext db, ISecretProtector protector, CancellationToken ct) =>
{
    var validationError = ValidateDatabaseRequest(request.Name, request.Host, request.DatabaseName, request.BackupDirectory, request.ScheduleCron);
    if (validationError is not null)
        return Results.BadRequest(new { message = validationError });

    var (normalizedHost, normalizedPort) = DatabaseIdentity.NormalizeSqlServerAddress(
        request.Host,
        request.Port);

    if (await HasDatabaseIdentityConflictAsync(
        db,
        null,
        DatabaseEngine.SqlServer,
        normalizedHost,
        normalizedPort,
        request.DatabaseName,
        ct))
    {
        return Results.Conflict(new { message = "این دیتابیس SQL Server قبلاً ثبت شده است." });
    }

    var endpoint = new DatabaseEndpoint
    {
        Name = request.Name.Trim(),
        Engine = DatabaseEngine.SqlServer,
        Host = normalizedHost,
        Port = normalizedPort,
        DatabaseName = request.DatabaseName.Trim(),
        Username = request.Username?.Trim() ?? string.Empty,
        ProtectedPassword = string.IsNullOrEmpty(request.Password) ? null : protector.Protect(request.Password),
        TrustServerCertificate = request.TrustServerCertificate,
        IsEnabled = request.IsEnabled
    };

    var policy = new BackupPolicy
    {
        DatabaseEndpointId = endpoint.Id,
        BackupDirectory = request.BackupDirectory.Trim(),
        MaxLocalBackups = Math.Clamp(request.MaxLocalBackups, 1, 1000),
        VerifyAfterBackup = request.VerifyAfterBackup,
        ScheduleCron = NormalizeCron(request.ScheduleCron),
        IsEnabled = request.IsEnabled
    };

    db.DatabaseEndpoints.Add(endpoint);
    db.BackupPolicies.Add(policy);
    try
    {
        await db.SaveChangesAsync(ct);
    }
    catch (DbUpdateException ex) when (IsDatabaseIdentityConflict(ex))
    {
        return Results.Conflict(new { message = "این دیتابیس SQL Server قبلاً ثبت شده است." });
    }
    return Results.Created($"/api/databases/{endpoint.Id}", ToDatabaseResponse(endpoint, policy));
});

app.MapPut("/api/databases/{id:guid}", async (Guid id, UpdateDatabaseRequest request, OdinVaultDbContext db, ISecretProtector protector, CancellationToken ct) =>
{
    var endpoint = await db.DatabaseEndpoints.FirstOrDefaultAsync(x => x.Id == id, ct);
    if (endpoint is null)
        return Results.NotFound(new { message = "Database endpoint was not found." });
    if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Host) || string.IsNullOrWhiteSpace(request.DatabaseName))
        return Results.BadRequest(new { message = "Name, host and databaseName are required." });

    var (normalizedHost, normalizedPort) = DatabaseIdentity.NormalizeSqlServerAddress(
        request.Host,
        request.Port);

    if (await HasDatabaseIdentityConflictAsync(
        db,
        id,
        DatabaseEngine.SqlServer,
        normalizedHost,
        normalizedPort,
        request.DatabaseName,
        ct))
    {
        return Results.Conflict(new { message = "این دیتابیس SQL Server قبلاً با یک اتصال دیگر ثبت شده است." });
    }

    endpoint.Name = request.Name.Trim();
    endpoint.Host = normalizedHost;
    endpoint.Port = normalizedPort;
    endpoint.DatabaseName = request.DatabaseName.Trim();
    endpoint.Username = request.Username?.Trim() ?? string.Empty;
    endpoint.TrustServerCertificate = request.TrustServerCertificate;
    endpoint.IsEnabled = request.IsEnabled;
    if (request.ClearPassword)
        endpoint.ProtectedPassword = null;
    else if (request.Password is not null)
        endpoint.ProtectedPassword = protector.Protect(request.Password);

    try
    {
        await db.SaveChangesAsync(ct);
    }
    catch (DbUpdateException ex) when (IsDatabaseIdentityConflict(ex))
    {
        return Results.Conflict(new { message = "این دیتابیس SQL Server قبلاً با یک اتصال دیگر ثبت شده است." });
    }
    var policy = await db.BackupPolicies.FirstOrDefaultAsync(x => x.DatabaseEndpointId == id, ct);
    return Results.Ok(ToDatabaseResponse(endpoint, policy));
});

app.MapPut("/api/databases/{id:guid}/policy", async (Guid id, UpdateBackupPolicyRequest request, OdinVaultDbContext db, CancellationToken ct) =>
{
    if (!await db.DatabaseEndpoints.AnyAsync(x => x.Id == id, ct))
        return Results.NotFound(new { message = "Database endpoint was not found." });
    if (string.IsNullOrWhiteSpace(request.BackupDirectory))
        return Results.BadRequest(new { message = "backupDirectory is required." });
    var cronError = ValidateCron(request.ScheduleCron);
    if (cronError is not null)
        return Results.BadRequest(new { message = cronError });

    var policy = await db.BackupPolicies.FirstOrDefaultAsync(x => x.DatabaseEndpointId == id, ct);
    if (policy is null)
    {
        policy = new BackupPolicy { DatabaseEndpointId = id };
        db.BackupPolicies.Add(policy);
    }

    var normalizedCron = NormalizeCron(request.ScheduleCron);
    if (!string.Equals(policy.ScheduleCron, normalizedCron, StringComparison.Ordinal))
        policy.LastScheduledRunUtc = null;
    policy.BackupDirectory = request.BackupDirectory.Trim();
    policy.ScheduleCron = normalizedCron;
    policy.MaxLocalBackups = Math.Clamp(request.MaxLocalBackups, 1, 1000);
    policy.VerifyAfterBackup = request.VerifyAfterBackup;
    policy.IsEnabled = request.IsEnabled;
    await db.SaveChangesAsync(ct);
    return Results.Ok(policy);
});

app.MapDelete("/api/databases/{id:guid}", async (Guid id, bool deleteHistory, bool deleteFiles, OdinVaultDbContext db, CancellationToken ct) =>
{
    var endpoint = await db.DatabaseEndpoints.FirstOrDefaultAsync(x => x.Id == id, ct);
    if (endpoint is null)
        return Results.NotFound(new { message = "Database endpoint was not found." });

    var hasActiveJob = await db.BackupJobs.AnyAsync(
        x => x.DatabaseEndpointId == id &&
             (x.Status == BackupJobStatus.Queued || x.Status == BackupJobStatus.Running),
        ct);
    if (hasActiveJob)
        return Results.Conflict(new { message = "A backup job is queued or running for this database." });

    if (await db.BackupRecords.AnyAsync(x => x.DatabaseEndpointId == id && x.Status == BackupStatus.Running, ct))
        return Results.Conflict(new { message = "A backup is currently running for this database." });

    var records = await db.BackupRecords.Where(x => x.DatabaseEndpointId == id).ToListAsync(ct);
    var hasJobHistory = await db.BackupJobs.AnyAsync(x => x.DatabaseEndpointId == id, ct);
    if ((records.Count > 0 || hasJobHistory) && !deleteHistory)
    {
        return Results.Conflict(new
        {
            message = "Backup or job history exists. Retry with deleteHistory=true if you want to remove this database configuration and its history."
        });
    }

    if (deleteFiles)
    {
        foreach (var record in records)
        {
            if (!string.IsNullOrWhiteSpace(record.FilePath) && File.Exists(record.FilePath))
            {
                try { File.Delete(record.FilePath); }
                catch (Exception ex) { app.Logger.LogWarning(ex, "Could not delete backup file {FilePath}.", record.FilePath); }
            }
        }
    }

    var links = await db.DatabaseStorageTargets.Where(x => x.DatabaseEndpointId == id).ToListAsync(ct);
    db.DatabaseStorageTargets.RemoveRange(links);
    var policy = await db.BackupPolicies.FirstOrDefaultAsync(x => x.DatabaseEndpointId == id, ct);
    if (policy is not null)
        db.BackupPolicies.Remove(policy);

    if (deleteHistory)
    {
        var jobs = await db.BackupJobs.Where(x => x.DatabaseEndpointId == id).ToListAsync(ct);
        db.BackupJobs.RemoveRange(jobs);

        var recordIds = records.Select(x => x.Id).ToList();
        var replicas = await db.BackupReplicas.Where(x => recordIds.Contains(x.BackupRecordId)).ToListAsync(ct);
        db.BackupReplicas.RemoveRange(replicas);
        db.BackupRecords.RemoveRange(records);
    }

    db.DatabaseEndpoints.Remove(endpoint);
    await db.SaveChangesAsync(ct);
    return Results.NoContent();
});

app.MapPost("/api/databases/{id:guid}/test", async (Guid id, BackupOrchestrator orchestrator, CancellationToken ct) =>
{
    try { await orchestrator.TestConnectionAsync(id, ct); return Results.Ok(new { success = true }); }
    catch (KeyNotFoundException ex) { return Results.NotFound(new { success = false, message = ex.Message }); }
    catch (Exception ex) { return Results.BadRequest(new { success = false, message = ex.Message }); }
});

app.MapPost("/api/databases/{id:guid}/backups", async (
    Guid id,
    HttpRequest request,
    OdinVaultDbContext db,
    IBackupJobStore jobs,
    CancellationToken ct) =>
{
    var endpoint = await db.DatabaseEndpoints.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
    var policy = await db.BackupPolicies.AsNoTracking().FirstOrDefaultAsync(x => x.DatabaseEndpointId == id, ct);
    if (endpoint is null)
        return Results.NotFound(new { message = "Database endpoint was not found." });
    if (!endpoint.IsEnabled || policy?.IsEnabled != true)
        return Results.BadRequest(new { message = "Database or backup policy is disabled." });

    var requestId = request.Headers.TryGetValue("X-OdinVault-Request-Id", out var values) &&
                    Guid.TryParse(values.FirstOrDefault(), out var parsedRequestId) &&
                    parsedRequestId != Guid.Empty
        ? parsedRequestId
        : Guid.NewGuid();

    var enqueue = await jobs.EnqueueAsync(requestId, id, ct);
    if (enqueue.Status == BackupJobEnqueueStatus.RequestConflict)
        return Results.Conflict(new { message = "The request id was already used for another database." });
    if (enqueue.Status == BackupJobEnqueueStatus.ActiveConflict)
        return Results.Conflict(new { message = "A backup job is already queued or running for this database." });
    if (enqueue.Status == BackupJobEnqueueStatus.QueueFull)
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    if (enqueue.Job is null)
        return Results.StatusCode(StatusCodes.Status500InternalServerError);

    var jobId = enqueue.Job.Id;
    while (true)
    {
        var job = await jobs.GetAsync(jobId, ct);
        if (job is null)
            return Results.NotFound(new { message = "Backup job was not found." });

        if (job.Status == BackupJobStatus.Succeeded && job.BackupRecordId is Guid backupRecordId)
        {
            var backup = await db.BackupRecords.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == backupRecordId, ct);
            return backup is null
                ? Results.Problem("Backup job completed but its backup record was not found.")
                : Results.Ok(backup);
        }

        if (job.Status is BackupJobStatus.Failed or BackupJobStatus.Interrupted)
            return Results.BadRequest(new { message = job.ErrorMessage ?? "Backup did not complete successfully." });

        await Task.Delay(500, ct);
    }
});

app.MapGet("/api/databases/{id:guid}/backups", async (Guid id, int? take, OdinVaultDbContext db, CancellationToken ct) =>
{
    if (!await db.DatabaseEndpoints.AnyAsync(x => x.Id == id, ct))
        return Results.NotFound(new { message = "Database endpoint was not found." });
    var limit = Math.Clamp(take ?? 100, 1, 500);
    var records = await db.BackupRecords.Where(x => x.DatabaseEndpointId == id).OrderByDescending(x => x.StartedAtUtc).Take(limit).ToListAsync(ct);
    return Results.Ok(records);
});

app.MapGet("/api/backups/{id:guid}/download", async (Guid id, OdinVaultDbContext db, HttpContext context, CancellationToken ct) =>
{
    var record = await db.BackupRecords.FirstOrDefaultAsync(x => x.Id == id, ct);
    if (record is null)
        return Results.NotFound(new { message = "Backup was not found." });
    if (record.Status != BackupStatus.Succeeded || string.IsNullOrWhiteSpace(record.FilePath) || !File.Exists(record.FilePath))
        return Results.NotFound(new { message = "Backup file is not available on this agent." });
    if (!record.LocalFileAvailable || record.VerificationStatus is VerificationStatus.Pending or VerificationStatus.Failed)
        return Results.Conflict(new { message = "Backup is unavailable or has not passed verification." });
    context.Response.Headers.CacheControl = "private, no-store";
    // Older clients keep the existing zero-extra-read path. Hash and serve the same
    // open handle so retention or replacement cannot switch files between the two.
    if (context.Request.Headers["X-OdinVault-Want-SHA256"].ToString() == "1")
    {
        var stream = new FileStream(record.FilePath, FileMode.Open, FileAccess.Read,
            FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            var digest = await System.Security.Cryptography.SHA256.HashDataAsync(stream, ct);
            stream.Position = 0;
            context.Response.Headers["X-OdinVault-SHA256"] = Convert.ToHexString(digest);
            return Results.File(stream, "application/octet-stream", record.FileName,
                lastModified: File.GetLastWriteTimeUtc(record.FilePath), enableRangeProcessing: true);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    return Results.File(record.FilePath, "application/octet-stream", record.FileName, enableRangeProcessing: true);
});

app.MapBackupJobs();
app.MapDashboardEndpoints();
app.MapDatabaseOverviewEndpoints();
app.MapBackupOverviewEndpoints();
app.MapRestoreEndpoints();
app.MapAlertEndpoints();
app.MapReportEndpoints();
app.MapStorageEndpoints();
app.MapReplicaTargetEndpoints();
app.MapReplicaEndpoints(app.Services.GetRequiredService<ReplicaSettings>());
app.Run();

static object ToDatabaseResponse(DatabaseEndpoint endpoint, BackupPolicy? policy) => new
{
    endpoint.Id,
    endpoint.Name,
    endpoint.Engine,
    endpoint.Host,
    endpoint.Port,
    endpoint.DatabaseName,
    endpoint.Username,
    hasPassword = !string.IsNullOrWhiteSpace(endpoint.ProtectedPassword),
    endpoint.TrustServerCertificate,
    endpoint.IsEnabled,
    endpoint.CreatedAtUtc,
    policy = policy is null ? null : new
    {
        policy.BackupDirectory,
        policy.ScheduleCron,
        policy.MaxLocalBackups,
        policy.VerifyAfterBackup,
        policy.IsEnabled,
        policy.LastScheduledRunUtc
    }
};

static async Task<bool> HasDatabaseIdentityConflictAsync(
    OdinVaultDbContext db,
    Guid? excludedId,
    DatabaseEngine engine,
    string host,
    int? port,
    string databaseName,
    CancellationToken cancellationToken)
{
    var requestedIdentity = DatabaseIdentity.Create(engine, host, port, databaseName);
    var endpoints = await db.DatabaseEndpoints
        .AsNoTracking()
        .Where(x => x.Engine == engine && (!excludedId.HasValue || x.Id != excludedId.Value))
        .Select(x => new { x.Engine, x.Host, x.Port, x.DatabaseName })
        .ToListAsync(cancellationToken);

    return endpoints.Any(x =>
        string.Equals(
            DatabaseIdentity.Create(x.Engine, x.Host, x.Port, x.DatabaseName),
            requestedIdentity,
            StringComparison.Ordinal));
}

static bool IsDatabaseIdentityConflict(DbUpdateException exception) =>
    exception.InnerException is Microsoft.Data.Sqlite.SqliteException sqlite &&
    sqlite.SqliteErrorCode == 19 &&
    sqlite.Message.Contains("database_endpoint_identity_conflict", StringComparison.OrdinalIgnoreCase);

static string? ValidateDatabaseRequest(string name, string host, string databaseName, string backupDirectory, string? cron)
{
    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(databaseName) || string.IsNullOrWhiteSpace(backupDirectory))
        return "Name, host, databaseName and backupDirectory are required.";
    return ValidateCron(cron);
}

static string? ValidateCron(string? cron)
{
    if (string.IsNullOrWhiteSpace(cron))
        return null;

    var expressions = cron
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    if (expressions.Length == 0)
        return "Invalid cron schedule.";

    try
    {
        foreach (var expression in expressions)
            CronExpression.Parse(expression, CronFormat.Standard);

        return null;
    }
    catch (CronFormatException ex)
    {
        return $"Invalid cron expression: {ex.Message}";
    }
}

static string? NormalizeCron(string? cron)
{
    if (string.IsNullOrWhiteSpace(cron))
        return null;

    var expressions = cron
        .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    return expressions.Length == 0
        ? null
        : string.Join(';', expressions);
}

public sealed record DiscoverSqlServerRequest(string Host, int? Port, string? Username, string? Password, bool TrustServerCertificate = true);
public sealed record CreateDatabaseRequest(string Name, string Host, int? Port, string DatabaseName, string? Username, string? Password, bool TrustServerCertificate, string BackupDirectory, int MaxLocalBackups = 7, bool VerifyAfterBackup = true, string? ScheduleCron = null, bool IsEnabled = true);
public sealed record UpdateDatabaseRequest(string Name, string Host, int? Port, string DatabaseName, string? Username, string? Password, bool ClearPassword, bool TrustServerCertificate, bool IsEnabled);
public sealed record UpdateBackupPolicyRequest(string BackupDirectory, int MaxLocalBackups, bool VerifyAfterBackup, string? ScheduleCron, bool IsEnabled);

public partial class Program { }
