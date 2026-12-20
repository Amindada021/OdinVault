import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:odinvault_mobile/odinvault/app_update.dart';

void main() {
  testWidgets('checking an available release does not download or install automatically',
      (tester) async {
    const channel = MethodChannel('odinvault/update');
    final calls = <String>[];
    final messenger = TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
    messenger.setMockMethodCallHandler(channel, (call) async {
      calls.add(call.method);
      switch (call.method) {
        case 'check':
          return {'installed': '1.4.0', 'available': '1.4.1', 'size': 1048576};
        case 'download':
          expect(call.arguments, {'version': '1.4.1'});
          return true;
        case 'install':
          return 'permission';
        default:
          throw MissingPluginException();
      }
    });
    addTearDown(() => messenger.setMockMethodCallHandler(channel, null));

    await tester.pumpWidget(const MaterialApp(home: Scaffold(body: AppUpdateDialog())));
    await tester.pumpAndSettle();
    expect(calls, ['check']);
    expect(find.text('نسخه جدید: 1.4.1'), findsOneWidget);
    await tester.tap(find.text('دریافت نسخه جدید'));
    await tester.pumpAndSettle();
    expect(calls, ['check', 'download']);
    await tester.tap(find.text('نصب نسخه جدید'));
    await tester.pumpAndSettle();
    expect(calls, ['check', 'download', 'install']);
    expect(find.textContaining('اجازه نصب از این منبع'), findsOneWidget);
  });
}
