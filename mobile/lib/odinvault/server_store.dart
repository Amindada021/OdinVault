import 'dart:convert';

import 'package:odinvault_mobile/odinvault/models.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';

class OdinVaultServerStore {
  OdinVaultServerStore({FlutterSecureStorage? storage})
      // Never let a transient Android Keystore error silently erase connections.
      // Keep the existing namespace and encryption algorithms for installed users.
      : _storage = storage ?? const FlutterSecureStorage(
          aOptions: AndroidOptions(resetOnError: false),
        );

  static const _key = 'odinvault_servers_v1';
  final FlutterSecureStorage _storage;

  Future<List<OdinVaultServer>> load() async {
    final raw = await _storage.read(key: _key);
    if (raw == null) return <OdinVaultServer>[];
    final decoded = jsonDecode(raw);
    if (decoded is! List || decoded.any((entry) => entry is! Map)) {
      throw const FormatException('Invalid server list');
    }
    return decoded
        .cast<Map>()
        .map((e) => OdinVaultServer.fromJson(Map<String, dynamic>.from(e)))
        .toList();
  }

  Future<void> save(List<OdinVaultServer> servers) => _storage.write(
        key: _key,
        value: jsonEncode(servers.map((e) => e.toJson()).toList()),
      );
}
