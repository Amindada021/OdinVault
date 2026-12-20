import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

/// Only checks GitHub when opened by the user; no periodic background requests.
class AppUpdateDialog extends StatefulWidget {
  const AppUpdateDialog({super.key});

  @override
  State<AppUpdateDialog> createState() => _AppUpdateDialogState();
}

class _AppUpdateDialogState extends State<AppUpdateDialog> {
  static const _bridge = MethodChannel('odinvault/update');
  String? _installed;
  String? _available;
  int? _size;
  String? _message;
  bool _busy = false;
  bool _downloaded = false;

  @override
  void initState() {
    super.initState();
    _check();
  }

  Future<void> _run(Future<void> Function() action) async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _message = null;
    });
    try {
      await action();
    } on PlatformException catch (e) {
      if (mounted) setState(() => _message = e.message ?? 'به‌روزرسانی ناموفق بود.');
    } catch (_) {
      if (mounted) setState(() => _message = 'امکان بررسی یا دریافت به‌روزرسانی وجود ندارد.');
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _check() => _run(() async {
    setState(() {
      _available = null;
      _size = null;
      _installed = null;
      _downloaded = false;
    });
    final result = await _bridge.invokeMapMethod<String, dynamic>('check');
    if (!mounted || result == null) return;
    setState(() {
      _installed = result['installed'] as String?;
      _available = result['available'] as String?;
      _size = (result['size'] as num?)?.toInt();
    });
  });

  Future<void> _download() => _run(() async {
    final version = _available;
    if (version == null) return;
    final success = await _bridge.invokeMethod<bool>('download', {'version': version});
    if (mounted && success == true) {
      setState(() {
        _downloaded = true;
        _message = 'فایل و امضای نسخه جدید بررسی شدند. اکنون می‌توانید آن را نصب کنید.';
      });
    }
  });

  Future<void> _install() => _run(() async {
    final status = await _bridge.invokeMethod<String>('install');
    if (!mounted) return;
    if (status == 'permission') {
      setState(() => _message = 'اجازه نصب از این منبع را برای OdinVault فعال کنید، به این صفحه برگردید و دوباره نصب را بزنید.');
    }
  });

  @override
  Widget build(BuildContext context) => AlertDialog(
    title: const Text('به‌روزرسانی OdinVault'),
    content: SingleChildScrollView(
      child: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          if (_installed != null) Text('نسخه نصب‌شده: $_installed'),
          if (_available != null) ...[
            const SizedBox(height: 8),
            Text('نسخه جدید: $_available'),
            if (_size != null) Text('حجم دریافت: ${(_size! / 1048576).toStringAsFixed(1)} MB'),
            const Text('از GitHub رسمی دریافت می‌شود. نصب پس از تأیید شما توسط Android انجام می‌شود.'),
          ] else if (_installed != null && !_busy && _message == null)
            const Text('آخرین نسخه را نصب کرده‌اید.'),
          if (_busy) ...[
            const SizedBox(height: 12),
            const LinearProgressIndicator(),
            const SizedBox(height: 8),
            const Text('در حال بررسی یا دریافت فایل…'),
          ],
          if (_message != null) ...[
            const SizedBox(height: 12),
            Text(_message!),
          ],
        ],
      ),
    ),
    actions: [
      TextButton(onPressed: () => Navigator.pop(context), child: const Text('بستن')),
      TextButton(onPressed: _busy ? null : _check, child: const Text('بررسی مجدد')),
      if (_available != null)
        FilledButton(
          onPressed: _busy ? null : (_downloaded ? _install : _download),
          child: Text(_downloaded ? 'نصب نسخه جدید' : 'دریافت نسخه جدید'),
        ),
    ],
  );
}
