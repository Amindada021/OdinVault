"""Configure a freshly generated Flutter Android host. Never writes signing secrets."""
import argparse
from pathlib import Path
import re
import shutil

from android_manifest import process

parser = argparse.ArgumentParser()
parser.add_argument("--preview", action="store_true", help="Separate application ID and local debug signing")
args = parser.parse_args()
app = Path("android/app")
main = app / "src/main"
kotlin = main / "kotlin/com/odinvault/odinvault_mobile"
template = Path("platform_templates")
gradle = app / "build.gradle.kts"
text = gradle.read_text(encoding="utf-8")


def change(pattern, replacement):
    global text
    text, count = re.subn(pattern, lambda _: replacement, text)
    if count != 1:
        raise SystemExit(f"Unexpected Flutter Gradle template: {pattern}")


change(r"compileOptions\s*\{", "compileOptions {\n        isCoreLibraryDesugaringEnabled = true")
text += '\ndependencies {\n    coreLibraryDesugaring("com.android.tools:desugar_jdk_libs:2.1.5")\n}\n'
if args.preview:
    change(r'applicationId\s*=\s*"com\.odinvault\.odinvault_mobile"',
           'applicationId = "com.odinvault.odinvault_mobile.preview"')
else:
    change(r'buildTypes\s*\{', '''signingConfigs {
        create("release") {
            storeFile = file(System.getenv("ANDROID_KEYSTORE_PATH") ?: error("Missing keystore"))
            storePassword = System.getenv("ANDROID_STORE_PASSWORD")
            keyAlias = System.getenv("ANDROID_KEY_ALIAS")
            keyPassword = System.getenv("ANDROID_KEY_PASSWORD")
        }
    }
    buildTypes {''')
    change(r'signingConfig\s*=\s*signingConfigs.getByName\("debug"\)',
           'signingConfig = signingConfigs.getByName("release")')

gradle.write_text(text, encoding="utf-8")
kotlin.mkdir(parents=True, exist_ok=True)
for name in ("MainActivity.kt", "BackupDownloadService.kt", "AppUpdater.kt"):
    shutil.copyfile(template / name, kotlin / name)
shutil.copytree(template / "res", main / "res", dirs_exist_ok=True)
process(main / "AndroidManifest.xml", configure=True, preview=args.preview)
