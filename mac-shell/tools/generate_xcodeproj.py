"""Generates mac-shell/PadNook.xcodeproj (project.pbxproj + shared scheme), Info.plist and the AppIcon.
Run it again after adding or removing Swift files:  python mac-shell/tools/generate_xcodeproj.py
It finds the .swift files in PadNook/Sources by itself. Signing: Danilo Di Massimo's team.
The server (dotnet publish osx-arm64) must be in mac-shell/server: a Run Script phase copies it into
Contents/MacOS and signs it with the app's identity."""
import hashlib
import json
import os
import sys

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
REPO = os.path.normpath(os.path.join(ROOT, ".."))
NAME = "PadNook"
TEAM_ID = "3W97KFX8PN"
BUNDLE_ID = "it.agaresfx.padnook"
VERSION = sys.argv[1] if len(sys.argv) > 1 else "1.21.0"
APP = os.path.join(ROOT, NAME)
SOURCES = sorted(f for f in os.listdir(os.path.join(APP, "Sources")) if f.endswith(".swift"))


def oid(name):
    return hashlib.md5(("padnook-mac." + name).encode()).hexdigest()[:24].upper()


INFO_PLIST = """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>CFBundleDevelopmentRegion</key>
	<string>it</string>
	<key>CFBundleDisplayName</key>
	<string>PadNook</string>
	<key>CFBundleExecutable</key>
	<string>$(EXECUTABLE_NAME)</string>
	<key>CFBundleIconName</key>
	<string>AppIcon</string>
	<key>CFBundleIdentifier</key>
	<string>$(PRODUCT_BUNDLE_IDENTIFIER)</string>
	<key>CFBundleInfoDictionaryVersion</key>
	<string>6.0</string>
	<key>CFBundleName</key>
	<string>PadNook</string>
	<key>CFBundlePackageType</key>
	<string>APPL</string>
	<key>CFBundleShortVersionString</key>
	<string>$(MARKETING_VERSION)</string>
	<key>CFBundleVersion</key>
	<string>$(CURRENT_PROJECT_VERSION)</string>
	<key>LSApplicationCategoryType</key>
	<string>public.app-category.utilities</string>
	<key>LSMinimumSystemVersion</key>
	<string>$(MACOSX_DEPLOYMENT_TARGET)</string>
	<key>LSUIElement</key>
	<true/>
	<key>NSAppTransportSecurity</key>
	<dict>
		<key>NSAllowsLocalNetworking</key>
		<true/>
	</dict>
	<key>NSAppleEventsUsageDescription</key>
	<string>PadNook usa AppleScript per i comandi nel Terminale, lo spegnimento e il brano in riproduzione.</string>
	<key>NSLocalNetworkUsageDescription</key>
	<string>PadNook riceve i comandi da iPhone e iPad sulla tua rete Wi-Fi.</string>
	<key>NSHumanReadableCopyright</key>
	<string>MIT License</string>
</dict>
</plist>
"""

# Copies the .NET server next to the app's executable and signs every Mach-O with the app's identity,
# before Xcode signs the bundle itself.
SCRIPT = r'''set -e
SRC="$SRCROOT/server"
DST="$TARGET_BUILD_DIR/$CONTENTS_FOLDER_PATH/MacOS"
# Split download (two files under the 30 MB limit): the second part may still be in Downloads or on the Desktop.
# Each split build has its own tag (PadNookServer.<tag>.part1/.part2), so an older part2 is never used.
P1=$(ls "$SRC"/PadNookServer.*.part1 2>/dev/null | head -n 1 || true)
if [ -n "$P1" ]; then
  TAG=$(basename "$P1" .part1)
  TAG=${TAG#PadNookServer.}
  P2=""
  for d in "$SRC" "$HOME/Downloads" "$HOME/Desktop"; do
    if [ -f "$d/PadNookServer.$TAG.part2" ]; then P2="$d/PadNookServer.$TAG.part2"; break; fi
  done
  if [ -z "$P2" ]; then
    echo "error: manca PadNookServer.$TAG.part2: scaricalo nella cartella Download e premi di nuovo Run"
    exit 1
  fi
  cat "$P1" "$P2" > "$SRC/PadNookServer"
  chmod +x "$SRC/PadNookServer"
  rm -f "$P1"
fi
if [ ! -f "$SRC/PadNookServer" ]; then
  echo "error: manca mac-shell/server/PadNookServer: rigenera lo ZIP con build-mac.ps1"
  exit 1
fi
mkdir -p "$DST"
IDENTITY="${EXPANDED_CODE_SIGN_IDENTITY:--}"
for f in "$SRC"/*; do
  n=$(basename "$f")
  case "$n" in *.pdb|*.dbg|*.dSYM|*.part1|*.part2) continue;; esac
  rm -rf "$DST/$n"
  cp -R "$f" "$DST/$n"
  xattr -cr "$DST/$n" 2>/dev/null || true
  if [ "$n" = "PadNookServer" ] || [ "${n##*.}" = "dylib" ]; then
    chmod +x "$DST/$n"
    codesign --force --timestamp=none --sign "$IDENTITY" "$DST/$n"
  fi
done
'''


def write_info_plist():
    with open(os.path.join(APP, "Info.plist"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write(INFO_PLIST)


def write_assets():
    from PIL import Image, ImageDraw

    assets = os.path.join(APP, "Assets.xcassets")
    icon_dir = os.path.join(assets, "AppIcon.appiconset")
    os.makedirs(icon_dir, exist_ok=True)
    with open(os.path.join(assets, "Contents.json"), "w", encoding="utf-8", newline="\n") as fh:
        json.dump({"info": {"author": "xcode", "version": 1}}, fh, indent=2)

    # macOS icon grid: an 824 rounded square centred on a 1024 canvas, with a soft shadow.
    src = Image.open(os.path.join(REPO, "padnook-icon.png")).convert("RGBA")
    big = Image.new("RGBA", (1024, 1024), (0, 0, 0, 0))
    body = src.resize((824, 824), Image.LANCZOS)
    mask = Image.new("L", (824 * 4, 824 * 4), 0)
    ImageDraw.Draw(mask).rounded_rectangle((0, 0, 824 * 4 - 1, 824 * 4 - 1), radius=185 * 4, fill=255)
    mask = mask.resize((824, 824), Image.LANCZOS)
    shadow = Image.new("RGBA", (1024, 1024), (0, 0, 0, 0))
    from PIL import ImageFilter
    sh = Image.new("RGBA", (824, 824), (0, 0, 0, 90))
    shadow.paste(sh, (100, 112), mask)
    shadow = shadow.filter(ImageFilter.GaussianBlur(14))
    big.alpha_composite(shadow)
    layer = Image.new("RGBA", (1024, 1024), (0, 0, 0, 0))
    layer.paste(body, (100, 100), mask)
    big.alpha_composite(layer)

    images = []
    for size in (16, 32, 128, 256, 512):
        for scale in (1, 2):
            px = size * scale
            fn = f"icon_{size}x{size}{'@2x' if scale == 2 else ''}.png"
            big.resize((px, px), Image.LANCZOS).save(os.path.join(icon_dir, fn))
            images.append({"filename": fn, "idiom": "mac", "scale": f"{scale}x", "size": f"{size}x{size}"})
    with open(os.path.join(icon_dir, "Contents.json"), "w", encoding="utf-8", newline="\n") as fh:
        json.dump({"images": images, "info": {"author": "xcode", "version": 1}}, fh, indent=2)


def q(s):
    return '"' + s.replace("\\", "\\\\").replace('"', '\\"').replace("\n", "\\n") + '"'


def write_project():
    L = []
    w = L.append
    w("// !$*UTF8*$!\n{\n\tarchiveVersion = 1;\n\tclasses = {\n\t};\n\tobjectVersion = 56;\n\tobjects = {\n")

    w("\n/* Begin PBXBuildFile section */\n")
    for f in SOURCES:
        w(f"\t\t{oid('bf' + f)} /* {f} in Sources */ = {{isa = PBXBuildFile; fileRef = {oid('fr' + f)} /* {f} */; }};\n")
    w(f"\t\t{oid('bfassets')} /* Assets.xcassets in Resources */ = {{isa = PBXBuildFile; fileRef = {oid('frassets')} /* Assets.xcassets */; }};\n")
    w("/* End PBXBuildFile section */\n\n/* Begin PBXFileReference section */\n")
    w(f"\t\t{oid('product')} /* {NAME}.app */ = {{isa = PBXFileReference; explicitFileType = wrapper.application; includeInIndex = 0; path = {NAME}.app; sourceTree = BUILT_PRODUCTS_DIR; }};\n")
    for f in SOURCES:
        w(f"\t\t{oid('fr' + f)} /* {f} */ = {{isa = PBXFileReference; lastKnownFileType = sourcecode.swift; path = {f}; sourceTree = \"<group>\"; }};\n")
    w(f"\t\t{oid('frassets')} /* Assets.xcassets */ = {{isa = PBXFileReference; lastKnownFileType = folder.assetcatalog; path = Assets.xcassets; sourceTree = \"<group>\"; }};\n")
    w(f"\t\t{oid('frinfo')} /* Info.plist */ = {{isa = PBXFileReference; lastKnownFileType = text.plist.xml; path = Info.plist; sourceTree = \"<group>\"; }};\n")
    w("/* End PBXFileReference section */\n\n/* Begin PBXFrameworksBuildPhase section */\n")
    w(f"\t\t{oid('frameworks')} /* Frameworks */ = {{\n\t\t\tisa = PBXFrameworksBuildPhase;\n\t\t\tbuildActionMask = 2147483647;\n\t\t\tfiles = (\n\t\t\t);\n\t\t\trunOnlyForDeploymentPostprocessing = 0;\n\t\t}};\n")
    w("/* End PBXFrameworksBuildPhase section */\n\n/* Begin PBXGroup section */\n")
    w(f"\t\t{oid('maingroup')} = {{\n\t\t\tisa = PBXGroup;\n\t\t\tchildren = (\n\t\t\t\t{oid('appgroup')} /* {NAME} */,\n\t\t\t\t{oid('products')} /* Products */,\n\t\t\t);\n\t\t\tsourceTree = \"<group>\";\n\t\t}};\n")
    w(f"\t\t{oid('products')} /* Products */ = {{\n\t\t\tisa = PBXGroup;\n\t\t\tchildren = (\n\t\t\t\t{oid('product')} /* {NAME}.app */,\n\t\t\t);\n\t\t\tname = Products;\n\t\t\tsourceTree = \"<group>\";\n\t\t}};\n")
    w(f"\t\t{oid('appgroup')} /* {NAME} */ = {{\n\t\t\tisa = PBXGroup;\n\t\t\tchildren = (\n\t\t\t\t{oid('gSources')} /* Sources */,\n"
      f"\t\t\t\t{oid('frassets')} /* Assets.xcassets */,\n\t\t\t\t{oid('frinfo')} /* Info.plist */,\n"
      f"\t\t\t);\n\t\t\tpath = {NAME};\n\t\t\tsourceTree = \"<group>\";\n\t\t}};\n")
    kids = "".join(f"\t\t\t\t{oid('fr' + f)} /* {f} */,\n" for f in SOURCES)
    w(f"\t\t{oid('gSources')} /* Sources */ = {{\n\t\t\tisa = PBXGroup;\n\t\t\tchildren = (\n{kids}\t\t\t);\n\t\t\tpath = Sources;\n\t\t\tsourceTree = \"<group>\";\n\t\t}};\n")
    w("/* End PBXGroup section */\n\n/* Begin PBXNativeTarget section */\n")
    w(f"\t\t{oid('target')} /* {NAME} */ = {{\n\t\t\tisa = PBXNativeTarget;\n"
      f"\t\t\tbuildConfigurationList = {oid('cltarget')} /* Build configuration list for PBXNativeTarget \"{NAME}\" */;\n"
      f"\t\t\tbuildPhases = (\n\t\t\t\t{oid('sources')} /* Sources */,\n\t\t\t\t{oid('frameworks')} /* Frameworks */,\n\t\t\t\t{oid('resources')} /* Resources */,\n"
      f"\t\t\t\t{oid('script')} /* Embed server */,\n\t\t\t);\n"
      f"\t\t\tbuildRules = (\n\t\t\t);\n\t\t\tdependencies = (\n\t\t\t);\n\t\t\tname = {NAME};\n\t\t\tproductName = {NAME};\n"
      f"\t\t\tproductReference = {oid('product')} /* {NAME}.app */;\n\t\t\tproductType = \"com.apple.product-type.application\";\n\t\t}};\n")
    w("/* End PBXNativeTarget section */\n\n/* Begin PBXProject section */\n")
    w(f"\t\t{oid('project')} /* Project object */ = {{\n\t\t\tisa = PBXProject;\n\t\t\tattributes = {{\n\t\t\t\tBuildIndependentTargetsInParallel = 1;\n"
      f"\t\t\t\tLastSwiftUpdateCheck = 1500;\n\t\t\t\tLastUpgradeCheck = 1500;\n\t\t\t\tTargetAttributes = {{\n\t\t\t\t\t{oid('target')} = {{\n"
      f"\t\t\t\t\t\tCreatedOnToolsVersion = 15.0;\n\t\t\t\t\t}};\n\t\t\t\t}};\n\t\t\t}};\n"
      f"\t\t\tbuildConfigurationList = {oid('clproject')} /* Build configuration list for PBXProject \"{NAME}\" */;\n"
      f"\t\t\tcompatibilityVersion = \"Xcode 14.0\";\n\t\t\tdevelopmentRegion = it;\n\t\t\thasScannedForEncodings = 0;\n"
      f"\t\t\tknownRegions = (\n\t\t\t\tit,\n\t\t\t\ten,\n\t\t\t\tBase,\n\t\t\t);\n\t\t\tmainGroup = {oid('maingroup')};\n"
      f"\t\t\tproductRefGroup = {oid('products')} /* Products */;\n\t\t\tprojectDirPath = \"\";\n\t\t\tprojectRoot = \"\";\n"
      f"\t\t\ttargets = (\n\t\t\t\t{oid('target')} /* {NAME} */,\n\t\t\t);\n\t\t}};\n")
    w("/* End PBXProject section */\n\n/* Begin PBXResourcesBuildPhase section */\n")
    w(f"\t\t{oid('resources')} /* Resources */ = {{\n\t\t\tisa = PBXResourcesBuildPhase;\n\t\t\tbuildActionMask = 2147483647;\n\t\t\tfiles = (\n"
      f"\t\t\t\t{oid('bfassets')} /* Assets.xcassets in Resources */,\n\t\t\t);\n\t\t\trunOnlyForDeploymentPostprocessing = 0;\n\t\t}};\n")
    w("/* End PBXResourcesBuildPhase section */\n\n/* Begin PBXShellScriptBuildPhase section */\n")
    w(f"\t\t{oid('script')} /* Embed server */ = {{\n\t\t\tisa = PBXShellScriptBuildPhase;\n\t\t\talwaysOutOfDate = 1;\n\t\t\tbuildActionMask = 2147483647;\n"
      f"\t\t\tfiles = (\n\t\t\t);\n\t\t\tinputFileListPaths = (\n\t\t\t);\n\t\t\tinputPaths = (\n\t\t\t);\n\t\t\tname = \"Embed server\";\n"
      f"\t\t\toutputFileListPaths = (\n\t\t\t);\n\t\t\toutputPaths = (\n\t\t\t);\n\t\t\trunOnlyForDeploymentPostprocessing = 0;\n"
      f"\t\t\tshellPath = /bin/sh;\n\t\t\tshellScript = {q(SCRIPT)};\n\t\t\tshowEnvVarsInLog = 0;\n\t\t}};\n")
    w("/* End PBXShellScriptBuildPhase section */\n\n/* Begin PBXSourcesBuildPhase section */\n")
    files = "".join(f"\t\t\t\t{oid('bf' + f)} /* {f} in Sources */,\n" for f in SOURCES)
    w(f"\t\t{oid('sources')} /* Sources */ = {{\n\t\t\tisa = PBXSourcesBuildPhase;\n\t\t\tbuildActionMask = 2147483647;\n\t\t\tfiles = (\n{files}\t\t\t);\n\t\t\trunOnlyForDeploymentPostprocessing = 0;\n\t\t}};\n")
    w("/* End PBXSourcesBuildPhase section */\n\n/* Begin XCBuildConfiguration section */\n")

    common = {
        "ALWAYS_SEARCH_USER_PATHS": "NO", "ASSETCATALOG_COMPILER_GENERATE_SWIFT_ASSET_SYMBOL_EXTENSIONS": "YES",
        "CLANG_ANALYZER_NONNULL": "YES", "CLANG_CXX_LANGUAGE_STANDARD": '"gnu++20"', "CLANG_ENABLE_MODULES": "YES",
        "CLANG_ENABLE_OBJC_ARC": "YES", "CLANG_WARN_BOOL_CONVERSION": "YES", "CLANG_WARN_COMMA": "YES",
        "CLANG_WARN_CONSTANT_CONVERSION": "YES", "CLANG_WARN_EMPTY_BODY": "YES", "CLANG_WARN_ENUM_CONVERSION": "YES",
        "CLANG_WARN_INFINITE_RECURSION": "YES", "CLANG_WARN_INT_CONVERSION": "YES", "CLANG_WARN_UNREACHABLE_CODE": "YES",
        "COPY_PHASE_STRIP": "NO", "ENABLE_STRICT_OBJC_MSGSEND": "YES", "ENABLE_USER_SCRIPT_SANDBOXING": "NO",
        "GCC_C_LANGUAGE_STANDARD": "gnu17", "GCC_NO_COMMON_BLOCKS": "YES", "GCC_WARN_ABOUT_RETURN_TYPE": "YES_ERROR",
        "GCC_WARN_UNUSED_VARIABLE": "YES", "MACOSX_DEPLOYMENT_TARGET": "13.0", "SDKROOT": "macosx",
    }
    debug = dict(common, **{
        "DEBUG_INFORMATION_FORMAT": "dwarf", "ENABLE_TESTABILITY": "YES", "GCC_DYNAMIC_NO_PIC": "NO",
        "GCC_OPTIMIZATION_LEVEL": "0", "GCC_PREPROCESSOR_DEFINITIONS": ['"DEBUG=1"', '"$(inherited)"'],
        "ONLY_ACTIVE_ARCH": "YES",
        "SWIFT_ACTIVE_COMPILATION_CONDITIONS": '"DEBUG $(inherited)"', "SWIFT_OPTIMIZATION_LEVEL": '"-Onone"',
    })
    release = dict(common, **{
        "DEBUG_INFORMATION_FORMAT": '"dwarf-with-dsym"', "ENABLE_NS_ASSERTIONS": "NO",
        "SWIFT_COMPILATION_MODE": "wholemodule",
    })
    target = {
        "ARCHS": "arm64", "ASSETCATALOG_COMPILER_APPICON_NAME": "AppIcon",
        "CODE_SIGN_IDENTITY": '"Apple Development"', "CODE_SIGN_STYLE": "Automatic", "COMBINE_HIDPI_IMAGES": "YES",
        "CURRENT_PROJECT_VERSION": "1", "DEVELOPMENT_TEAM": TEAM_ID, "ENABLE_HARDENED_RUNTIME": "NO",
        "GENERATE_INFOPLIST_FILE": "NO", "INFOPLIST_FILE": f"{NAME}/Info.plist",
        "LD_RUNPATH_SEARCH_PATHS": ['"$(inherited)"', '"@executable_path/../Frameworks"'],
        "MARKETING_VERSION": VERSION, "PRODUCT_BUNDLE_IDENTIFIER": BUNDLE_ID, "PRODUCT_NAME": '"$(TARGET_NAME)"',
        "SWIFT_VERSION": "5.0",
    }

    def cfg(key, name, settings):
        out = f"\t\t{oid(key)} /* {name} */ = {{\n\t\t\tisa = XCBuildConfiguration;\n\t\t\tbuildSettings = {{\n"
        for k in sorted(settings):
            v = settings[k]
            if isinstance(v, list):
                out += f"\t\t\t\t{k} = (\n" + "".join(f"\t\t\t\t\t{x},\n" for x in v) + "\t\t\t\t);\n"
            else:
                out += f"\t\t\t\t{k} = {v};\n"
        return out + f"\t\t\t}};\n\t\t\tname = {name};\n\t\t}};\n"

    w(cfg("cfgprojdebug", "Debug", debug))
    w(cfg("cfgprojrelease", "Release", release))
    w(cfg("cfgtargetDebug", "Debug", target))
    w(cfg("cfgtargetRelease", "Release", target))
    w("/* End XCBuildConfiguration section */\n\n/* Begin XCConfigurationList section */\n")
    for key, label, a, b in [("clproject", f'PBXProject "{NAME}"', "cfgprojdebug", "cfgprojrelease"),
                             ("cltarget", f'PBXNativeTarget "{NAME}"', "cfgtargetDebug", "cfgtargetRelease")]:
        w(f"\t\t{oid(key)} /* Build configuration list for {label} */ = {{\n\t\t\tisa = XCConfigurationList;\n"
          f"\t\t\tbuildConfigurations = (\n\t\t\t\t{oid(a)} /* Debug */,\n\t\t\t\t{oid(b)} /* Release */,\n\t\t\t);\n"
          f"\t\t\tdefaultConfigurationIsVisible = 0;\n\t\t\tdefaultConfigurationName = Release;\n\t\t}};\n")
    w("/* End XCConfigurationList section */\n\t};\n")
    w(f"\trootObject = {oid('project')} /* Project object */;\n}}\n")

    s = "".join(L)
    proj = os.path.join(ROOT, f"{NAME}.xcodeproj")
    os.makedirs(os.path.join(proj, "project.xcworkspace"), exist_ok=True)
    with open(os.path.join(proj, "project.pbxproj"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write(s)
    with open(os.path.join(proj, "project.xcworkspace", "contents.xcworkspacedata"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write('<?xml version="1.0" encoding="UTF-8"?>\n<Workspace\n   version = "1.0">\n   <FileRef\n      location = "self:">\n   </FileRef>\n</Workspace>\n')
    write_scheme(proj)


def write_scheme(proj):
    ref = (f'<BuildableReference BuildableIdentifier = "primary" BlueprintIdentifier = "{oid("target")}" '
           f'BuildableName = "{NAME}.app" BlueprintName = "{NAME}" ReferencedContainer = "container:{NAME}.xcodeproj">'
           '</BuildableReference>')
    xml = f'''<?xml version="1.0" encoding="UTF-8"?>
<Scheme LastUpgradeVersion = "1500" version = "1.7">
   <BuildAction parallelizeBuildables = "YES" buildImplicitDependencies = "YES">
      <BuildActionEntries>
         <BuildActionEntry buildForTesting = "YES" buildForRunning = "YES" buildForProfiling = "YES" buildForArchiving = "YES" buildForAnalyzing = "YES">
            {ref}
         </BuildActionEntry>
      </BuildActionEntries>
   </BuildAction>
   <TestAction buildConfiguration = "Debug" selectedDebuggerIdentifier = "Xcode.DebuggerFoundation.Debugger.LLDB" selectedLauncherIdentifier = "Xcode.DebuggerFoundation.Launcher.LLDB" shouldUseLaunchSchemeArgsEnv = "YES">
   </TestAction>
   <LaunchAction buildConfiguration = "Release" selectedDebuggerIdentifier = "Xcode.DebuggerFoundation.Debugger.LLDB" selectedLauncherIdentifier = "Xcode.DebuggerFoundation.Launcher.LLDB" launchStyle = "0" useCustomWorkingDirectory = "NO" ignoresPersistentStateOnLaunch = "NO" debugDocumentVersioning = "YES" debugServiceExtension = "internal" allowLocationSimulation = "YES">
      <BuildableProductRunnable runnableDebuggingMode = "0">
         {ref}
      </BuildableProductRunnable>
   </LaunchAction>
   <ProfileAction buildConfiguration = "Release" shouldUseLaunchSchemeArgsEnv = "YES" savedToolIdentifier = "" useCustomWorkingDirectory = "NO" debugDocumentVersioning = "YES">
   </ProfileAction>
   <AnalyzeAction buildConfiguration = "Debug">
   </AnalyzeAction>
   <ArchiveAction buildConfiguration = "Release" revealArchiveInOrganizer = "YES">
   </ArchiveAction>
</Scheme>
'''
    d = os.path.join(proj, "xcshareddata", "xcschemes")
    os.makedirs(d, exist_ok=True)
    with open(os.path.join(d, f"{NAME}.xcscheme"), "w", encoding="utf-8", newline="\n") as fh:
        fh.write(xml)


def main():
    write_info_plist()
    write_assets()
    write_project()
    print(f"{NAME}.xcodeproj generato: {len(SOURCES)} file Swift, versione {VERSION}, team {TEAM_ID}")


if __name__ == "__main__":
    main()
