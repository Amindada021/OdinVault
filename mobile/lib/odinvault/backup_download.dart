import 'dart:async';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'api_client.dart';
import 'models.dart';
import 'server_store.dart';
import 'monitoring_service.dart';

Future<void> showBackupDownload(BuildContext context, OdinVaultApiClient api,
    {required String databaseName, OdinVaultBackup? backup, String? databaseId}) => showDialog<void>(
  context: context,
  barrierDismissible: false,
  builder: (_) => _BackupDownload(api: api, backup: backup, databaseId: databaseId, databaseName: databaseName),
);

class _BackupDownload extends StatefulWidget {
  const _BackupDownload({required this.api, required this.databaseName, this.backup, this.databaseId});
  final OdinVaultApiClient api;
  final OdinVaultBackup? backup;
  final String? databaseId;
  final String databaseName;
  @override
  State<_BackupDownload> createState() => _BackupDownloadState();
}

class _BackupDownloadState extends State<_BackupDownload> with WidgetsBindingObserver {
  static const files = MethodChannel('odinvault/files');
  OdinVaultBackup? backup;
  String? jobId;
  String? requestId;
  String stage = 'queued';
  String? error;
  double? progress;
  int received = 0;
  int total = 0;
  bool busy = true;
  String? token;
  int speed = 0;
  bool verified = false;
  bool saved = false;
  bool closed = false;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    backup = widget.backup;
    run();
  }

  static bool askedForNotification = false;
  bool notifications = false;
  Completer<void>? _background;

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (state == AppLifecycleState.resumed) {
      _background?.complete();
      _background = null;
    } else {
      _background ??= Completer<void>();
    }
  }

  Future<void> checkNotifications() async {
    try {
      notifications = await MonitoringService.notificationPermissionGranted();
      if (!notifications && !askedForNotification && mounted) {
        askedForNotification = true;
        notifications = await MonitoringService.requestNotificationPermission();
      }
    } on PlatformException {
      notifications = false;
    }
  }

  Future<void> run() async {
    if (mounted) setState(() { busy = true; error = null; token = null; });
    if (stage == 'failed' && backup == null) {
      stage = 'queued';
      jobId = null;
      requestId = null;
    }
    try {
      if (backup == null) await waitForBackup();
      if (closed || backup == null) return;
      if (backup!.status != 2 || const {1, 3}.contains(backup!.verificationStatus)) throw const OdinVaultApiException('بکاپ آماده دانلود نیست.');
      if (_background != null) await _background!.future;
      if (closed) return;
      final folder = await files.invokeMethod<String>('ensureBackupFolder');
      if (folder == null) throw const OdinVaultApiException('برای ذخیره بکاپ، پوشه OdinVault را بسازید و انتخاب کنید.');
      if (closed) return;
      await checkNotifications();
      if (_background != null) await _background!.future;
      if (closed) return;
      token = await files.invokeMethod<String>('startBackupDownload', {
          'serverId': widget.api.serverId, 'baseUrl': widget.api.baseUrl, 'apiKey': widget.api.apiKey, 'backupId': backup!.id,
          'fileName': backup!.fileName, 'databaseName': widget.databaseName, 'agentName': widget.api.serverName, 'expectedSize': backup!.sizeBytes ?? 0,
      });
      while (!closed) {
        if (_background != null) await _background!.future;
        if (closed) return;
        final status = await downloadStatus();
        if (status.isEmpty) throw const OdinVaultApiException('وضعیت دانلود در دسترس نیست.');
        verified = status['verified'] == true;
        speed = status['speed'] as int? ?? 0;
        final state = status['state']?.toString() ?? 'starting';
        received = (status['received'] as num?)?.toInt() ?? 0;
        total = (status['total'] as num?)?.toInt() ?? (backup!.sizeBytes ?? 0);
        if (!mounted) return;
        setState(() {
          stage = state; progress = total > 0 ? (received / total).clamp(0.0, 1.0).toDouble() : null;
          saved = state == 'complete'; error = (state == 'failed' || state == 'cancelled') ? status['error']?.toString() : null;
          busy = activeDownloads.contains(state);
        });
        if (!busy) return;
        await Future<void>.delayed(const Duration(milliseconds: 700));
      }
    } catch (e) {
      if (mounted && !closed) setState(() { error = e is PlatformException ? e.message : OdinVaultApiException.from(e).message; busy = false; });
    }
  }

  Future<void> waitForBackup() async {
    if (jobId == null) {
      requestId ??= widget.api.createRequestId();
      final job = await widget.api.startBackupJob(widget.databaseId!, requestId: requestId!);
      jobId = job['id']?.toString();
      if (jobId == null || jobId!.isEmpty) {
        jobId = null;
        throw const OdinVaultApiException('پاسخ عملیات بکاپ معتبر نیست.');
      }
    }
    while (!closed) {
      if (_background != null) await _background!.future;
      if (closed) return;
      final job = await widget.api.backupJob(jobId!);
      if (job['stage'] == 'failed' || job['stage'] == 'interrupted' || job['status'] == 3 || job['status'] == 4) {
        stage = 'failed';
        throw OdinVaultApiException(job['error']?.toString() ?? job['errorMessage']?.toString() ?? 'بکاپ ناموفق بود.');
      }
      if (job['backup'] is Map) {
        final data = Map<String, dynamic>.from(job['backup'] as Map);
        final verification = (data['verificationStatus'] as num?)?.toInt();
        if (verification == 3) {
          stage = 'failed';
          throw const OdinVaultApiException('بکاپ ساخته شد، اما بررسی سلامت آن ناموفق بود؛ دانلود فایل تأییدنشده شروع نشد.');
        }
        final candidate = OdinVaultBackup.fromJson(data);
        final readyStage = const {'replicating', 'retention', 'complete'}.contains(job['stage']?.toString());
        if (candidate.status == 2 && verification != 1 && readyStage) {
          backup = candidate;
          return;
        }
      }
      if (job['stage'] == 'complete') {
        throw const OdinVaultApiException('فایل بکاپ آماده نیست. تاریخچه را بررسی کنید.');
      }
      if (mounted) {
        setState(() {
          stage = job['stage']?.toString() ?? 'backup';
          progress = (job['percent'] as num?)?.toDouble();
          if (progress != null) {
            progress = progress! / 100;
          }
        });
      }
      await Future<void>.delayed(const Duration(seconds: 2));
    }
  }

  Future<Map<dynamic, dynamic>> downloadStatus() async =>
      await files.invokeMethod<Map<dynamic, dynamic>>('backupDownloadStatus', {'token': token}) ?? <dynamic, dynamic>{};

  Future<void> command(String action) async {
    try {
      await files.invokeMethod<void>('downloadCommand', {'token': token, 'action': action});
    } on PlatformException {
      if (mounted) setState(() => error = 'عملیات دانلود انجام نشد.');
    }
  }

  @override
  void dispose() {
    closed = true;
    WidgetsBinding.instance.removeObserver(this);
    _background?.complete();
    super.dispose();
  }

  String get title => switch (stage) {
    'queued' => 'در صف ساخت بکاپ',
    'backup' => 'در حال ساخت بکاپ',
    'verify' => 'بررسی سلامت بکاپ',
    'waiting' => 'در صف دانلود',
    'retrying' => 'تلاش مجدد برای اتصال',
    'checking' => 'بررسی SHA-256',
    'paused' => 'دانلود متوقف شد',
    'starting' => 'آماده‌سازی دانلود',
    'downloading' => 'دریافت روی گوشی',
    'saving' => 'ذخیره روی گوشی',
    'complete' => 'فایل ذخیره شد',
    'cancelled' => 'دانلود لغو شد',
    'failed' => 'دانلود ناموفق',
    _ => 'آماده‌سازی فایل',
  };
  String bytes(int value) => value >= 1073741824 ? '${(value / 1073741824).toStringAsFixed(2)} GB' : '${(value / 1048576).toStringAsFixed(1)} MB';

  @override
  Widget build(BuildContext context) => AlertDialog(
      title: Text(title),
      scrollable: true,
      content: SizedBox(width: 360, child: Column(mainAxisSize: MainAxisSize.min, children: [
        const SizedBox(height: 16),
        SizedBox(width: 112, height: 112, child: Stack(alignment: Alignment.center, children: [
          SizedBox.expand(child: CircularProgressIndicator(value: progress, strokeWidth: 9,
              backgroundColor: Theme.of(context).colorScheme.surfaceContainerHighest)),
          Text(progress == null ? '•••' : '${(progress! * 100).floor()}٪', style: Theme.of(context).textTheme.headlineMedium),
        ])),
        const SizedBox(height: 24),
        if (backup != null) Text(backup!.fileName, textDirection: TextDirection.ltr, textAlign: TextAlign.center),
        if (activeDownloads.contains(stage) || stage == 'paused') ...[
          const SizedBox(height: 12),
          Text('${bytes(received)} / ${total > 0 ? bytes(total) : 'نامشخص'}', textDirection: TextDirection.ltr),
        ],
        const SizedBox(height: 12),
        if (stage == 'downloading' && speed > 0) Text(rateLabel(speed, total, received)),
        if (saved) Text(verified ? 'SHA-256 تأیید شد' : 'هش سرور در دسترس نبود'),
        if (saved)
          Text('بکاپ در پوشه OdinVault، داخل پوشه ${widget.databaseName} ذخیره شد.', textAlign: TextAlign.center)
        else if (stage == 'waiting')
          const Text('پس از پایان دانلود قبلی، دریافت شروع می‌شود. می‌توانید این پنجره را ببندید.')
        else if (stage == 'saving')
          const Text('در حال نوشتن فایل در پوشه انتخابی…')
        else if (busy && activeDownloads.contains(stage))
          Text(notifications
              ? 'پس از بستن این پنجره، پیشرفت و لغو از اعلان اندروید در دسترس است.'
              : 'اعلان‌ها خاموش‌اند. برای پیگیری به بکاپ‌های گوشی و سپس صف دانلود بروید.')
        else if (!busy && !saved)
          const Text('اگر فایل قابل شناسایی باشد، دریافت از محل توقف ادامه می‌یابد.'),
        if (error?.isNotEmpty == true) Padding(padding: const EdgeInsets.only(top: 12), child: Text(error!, style: TextStyle(color: Theme.of(context).colorScheme.error))),
      ])),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context), child: const Text('بستن')),
        if (busy && token != null && activeDownloads.contains(stage) && stage != 'saving') ...[
          TextButton(onPressed: () => command('pause'), child: const Text('توقف')),
          TextButton(onPressed: () => command('cancel'), child: const Text('لغو دانلود')),
        ],
        if (!busy && (stage == 'paused' || (error != null && stage != 'cancelled'))) FilledButton(onPressed: run, child: const Text('ادامه / تلاش مجدد')),
      ],

  );
}

const activeDownloads = {'waiting', 'starting', 'downloading', 'checking', 'saving', 'retrying'};

String rateLabel(int speed, int total, int received) {
  final rate = speed < 1048576 ? '${(speed / 1024).toStringAsFixed(1)} KB/s'
      : '${(speed / 1048576).toStringAsFixed(1)} MB/s';
  if (total <= received || speed <= 0) return rate;
  final seconds = ((total - received) / speed).ceil();
  return '$rate • حدود ${seconds ~/ 60} دقیقه و ${seconds % 60} ثانیه';
}

class DownloadsPage extends StatefulWidget {
  const DownloadsPage({super.key});
  @override
  State<DownloadsPage> createState() => _DownloadsPageState();
}

class _DownloadsPageState extends State<DownloadsPage> with WidgetsBindingObserver {
  static const files = MethodChannel('odinvault/files');
  List<Map>? rows;
  Timer? timer;
  bool visible = true;
  String? error;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    refresh();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    visible = state == AppLifecycleState.resumed;
    timer?.cancel();
    if (visible) refresh();
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    timer?.cancel();
    super.dispose();
  }

  Future<void> retry(Map row) async {
    try {
      final servers = await OdinVaultServerStore().load();
      final server = servers.where((s) => s.id == row['serverId']).firstOrNull;
      if (!mounted) return;
      if (server == null) throw StateError('missing server');
      final api = OdinVaultApiClient(server);
      final tree = await files.invokeMethod<String>('ensureBackupFolder');
      if (tree == null || !mounted) return;
      // The native side compares the address and backup ID with the original token.
      await files.invokeMethod<String>('startBackupDownload', {
        'priorToken': row['token'], 'serverId': server.id,
        'baseUrl': api.baseUrl, 'apiKey': api.apiKey, 'agentName': server.name,
        'backupId': row['backupId'], 'databaseName': row['databaseName'],
        'fileName': row['fileName'], 'expectedSize': row['total'],
      });
      if (mounted) await refresh();
    } catch (_) {
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(const SnackBar(
          content: Text('اتصال یا پوشه در دسترس نیست. از صفحه بکاپ دوباره اقدام کنید.')));
      }
    }
  }

  Future<void> refresh([String? token, String? action]) async {
    timer?.cancel();
    try {
      if (action != null) {
        await files.invokeMethod<void>('downloadCommand', {'token': token, 'action': action});
      }
      final data = await files.invokeListMethod<dynamic>('downloadHistory');
      if (!mounted) return;
      setState(() {
        rows = data?.whereType<Map>().toList() ?? [];
        error = null;
      });
      timer?.cancel();
      if (visible && rows!.any((item) => activeDownloads.contains(item['state']))) {
        timer = Timer(const Duration(seconds: 1), () => refresh());
      }
    } on PlatformException {
      if (mounted) setState(() => error = 'دریافت وضعیت دانلود ناموفق بود. دوباره تلاش کنید.');
    }
  }

  static const labels = {
    'waiting': 'در صف', 'starting': 'آماده‌سازی', 'downloading': 'در حال دریافت',
    'retrying': 'تلاش مجدد', 'checking': 'بررسی هش', 'saving': 'ذخیره',
    'paused': 'متوقف', 'cancelled': 'لغو شده', 'interrupted': 'قطع شده',
    'complete': 'ذخیره شده', 'failed': 'ناموفق',
  };

  @override
  Widget build(BuildContext context) => Scaffold(
    appBar: AppBar(title: const Text('صف و سوابق دانلود'), actions: [
      IconButton(onPressed: () => refresh(), tooltip: 'بروزرسانی', icon: const Icon(Icons.refresh)),
    ]),
    body: error != null ? Center(child: Text(error!)) : rows == null
        ? const Center(child: CircularProgressIndicator())
        : rows!.isEmpty ? const Center(child: Text('هنوز دانلودی ثبت نشده است.'))
        : ListView.builder(padding: const EdgeInsets.all(12), itemCount: rows!.length,
          itemBuilder: (_, index) {
            final row = rows![index];
            final state = row['state'] as String;
            final active = activeDownloads.contains(state);
            final total = row['total'] as int;
            final bytes = row['received'] as int;
            final speed = row['speed'] as int;
            final time = DateTime.fromMillisecondsSinceEpoch(row['updatedAt'] as int);
            final ratio = total > 0 ? (bytes / total).clamp(0.0, 1.0).toDouble() : null;
            return Card(child: Padding(padding: const EdgeInsets.all(16), child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                Text(row['fileName'] as String, textDirection: TextDirection.ltr,
                  style: Theme.of(context).textTheme.titleSmall),
                const SizedBox(height: 8),
                Text('${labels[state]} • ${time.toString().substring(0, 16)}'),
                if (active || state == 'paused') ...[
                  const SizedBox(height: 8),
                  LinearProgressIndicator(value: ratio),
                  Text('${(bytes / 1048576).toStringAsFixed(1)} MB'
                      '${ratio == null ? "" : " / ${(total / 1048576).toStringAsFixed(1)} MB • ${(ratio * 100).floor()}%"}',
                      textDirection: TextDirection.ltr),
                  if (speed > 0) Text(rateLabel(speed, total, bytes)),
                  if (state != 'saving') Wrap(children: [
                    TextButton(onPressed: () => refresh(row['token'], active ? 'pause' : 'resume'),
                        child: Text(active ? 'توقف' : 'ادامه')),
                    TextButton(onPressed: () => refresh(row['token'], 'cancel'), child: const Text('لغو')),
                  ]),
                ],
                if (state == 'complete') Text(row['verified'] == true ? 'SHA-256 تأیید شد' : 'بدون هش سرور'),
                if (row['error'] != '') Text(row['error'] as String),
                if (const {'interrupted', 'failed', 'cancelled'}.contains(state) &&
                    (row['token'] as String).length == 64 && row['serverId'] != null)
                  TextButton.icon(onPressed: () => retry(row), icon: const Icon(Icons.refresh),
                    label: const Text('ادامه / تلاش دوباره')),
              ],
            )));
          }),
  );
}
