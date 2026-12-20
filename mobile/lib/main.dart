import 'package:odinvault_mobile/odinvault/app.dart';
import 'package:odinvault_mobile/odinvault/monitoring_service.dart';
import 'package:flutter/material.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  try {
    await MonitoringService.initialize();
  } catch (e) {
    debugPrint('OdinVault monitoring initialization failed: ${e.runtimeType}');
  }
  runApp(const OdinVaultApp());
}
