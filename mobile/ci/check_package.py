"""Check packaged Release metadata, not source plists or intermediate manifests."""

import os
from pathlib import Path
import plistlib
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile


bundle_id = os.environ['BUNDLE_ID']
version = os.environ['DISPLAY_VERSION']
build = os.environ['BUILD_NUMBER']


def require(condition, message):
    if not condition:
        raise SystemExit(message)


def check_network_policy(archive, bundletool):
    policy = 'base/res/xml/crash_network.xml'
    require([p for p in archive.namelist() if p.endswith('/crash_network.xml')] == [policy],
            'Expected a single crash reporting network policy.')
    xml = subprocess.check_output(['java', '-cp', bundletool, Path(__file__).with_name('BundleXml.java')],
                                  input=archive.read(policy))
    expected = '''<network-security-config>
        <base-config cleartextTrafficPermitted="false"><trust-anchors/></base-config>
        <domain-config>
            <domain>o4512545015726080.ingest.us.sentry.io</domain>
            <trust-anchors><certificates src="system"/></trust-anchors>
        </domain-config>
    </network-security-config>'''
    require(ET.canonicalize(xml, strip_text=True) == ET.canonicalize(expected, strip_text=True),
            'Only the Tiny Clips Sentry host may use system TLS trust anchors.')


def check_android(bundle, bundletool, reporting):
    tool = ['java', '-jar', bundletool]
    subprocess.run([*tool, 'validate', f'--bundle={bundle}'], check=True, stdout=subprocess.DEVNULL)
    xml = subprocess.check_output([*tool, 'dump', 'manifest', f'--bundle={bundle}'])
    manifest = ET.fromstring(xml)
    ns = '{http://schemas.android.com/apk/res/android}'
    require((manifest.get('package'), manifest.get(ns + 'versionName'), manifest.get(ns + 'versionCode'))
            == (bundle_id, version, build), 'Unexpected Android application ID or version.')
    app = manifest.find('application')
    require(app is not None and app.get(ns + 'debuggable', 'false') == 'false'
            and app.get(ns + 'allowBackup') == 'false', 'Expected a non-debuggable application with backups disabled.')
    authority = f'{bundle_id}.images'
    providers = [p for p in app.findall('provider') if p.get(ns + 'authorities') == authority]
    require(len(providers) == 1 and providers[0].get(ns + 'exported') == 'false'
            and providers[0].get(ns + 'grantUriPermissions') == 'true',
            f'Expected a private {authority} provider with per-URI grants.')
    permissions = {item.attrib[ns + 'name'].removeprefix('android.permission.') for item in manifest
                   if item.tag.startswith('uses-permission')}
    forbidden = permissions & {'READ_EXTERNAL_STORAGE', 'WRITE_EXTERNAL_STORAGE', 'MANAGE_EXTERNAL_STORAGE',
                               'READ_MEDIA_IMAGES', 'READ_MEDIA_VIDEO'}
    require(not forbidden, f'Unexpected permissions: {forbidden}')
    require(('INTERNET' in permissions) == reporting, 'Only reporting builds may request INTERNET.')
    require(b'io.sentry' not in xml, 'Native Sentry registrations are not allowed.')
    if reporting:
        require(app.get(ns + 'usesCleartextTraffic') == 'false' and app.get(ns + 'networkSecurityConfig') == '@xml/crash_network'
                and b'com.google.android.datatransport' not in xml, 'Unexpected crash reporting network configuration.')
    with zipfile.ZipFile(bundle) as archive:
        files = archive.namelist()
        require(not any(f.startswith('META-INF/') and f.upper().endswith('.SF') for f in files),
                'Expected the unsigned bundle, not the SDK debug-signed copy.')
        require(not any('sentry' in f.lower() and f.endswith('.so') for f in files), 'Unexpected native Sentry library.')
        if reporting:
            check_network_policy(archive, bundletool)
        else:
            require('base/res/xml/crash_network.xml' not in files, 'Unexpected reporting network policy.')
        for abi in ('arm64-v8a', 'x86_64'):
            modules = archive.read(f'base/lib/{abi}/libassembly-store.so')
            for dll in (b'Sentry.dll', b'Sentry.Android.AssemblyReader.dll'):
                require((dll in modules) == reporting, f'Unexpected {abi} reporting modules.')
            for lib in ('libSkiaSharp.so', 'libHarfBuzzSharp.so', 'libmlkit_google_ocr_pipeline.so'):
                require(f'base/lib/{abi}/{lib}' in files, f'Missing {lib} for {abi}.')


def check_inbox(entitlements, identifier):
    require(f'group.{bundle_id}' in entitlements.get('com.apple.security.application-groups', [])
            and entitlements.get('com.apple.developer.default-data-protection') == 'NSFileProtectionComplete',
            f'{identifier}: expected group.{bundle_id} and Complete Data Protection.')


def check_signature(bundle, identifier, uuid):
    profile = plistlib.loads(subprocess.check_output(['security', 'cms', '-D', '-i', bundle / 'embedded.mobileprovision']))
    signed = plistlib.loads(subprocess.check_output(['codesign', '-d', '--entitlements', '-', '--xml', bundle]))
    require(profile['UUID'] == uuid and 'ProvisionedDevices' not in profile and not profile.get('ProvisionsAllDevices'),
            f'{identifier}: wrong distribution profile.')
    app_id = signed['application-identifier']
    team = signed['com.apple.developer.team-identifier']
    require(app_id.endswith('.' + identifier) and app_id == profile['Entitlements']['application-identifier']
            and team in profile['TeamIdentifier'], f'{identifier}: unexpected signing identity.')
    for entitlements in (signed, profile['Entitlements']):
        require(not entitlements.get('get-task-allow'), f'{identifier}: debugging must be disabled.')
        check_inbox(entitlements, identifier)
    return team


def check_ios(app, store, reporting):
    extensions = list((app / 'PlugIns').glob('*.appex'))
    require(len(extensions) == 1, 'Expected exactly one embedded Share Extension.')
    share = extensions[0]
    platform = 'iPhoneOS' if store else 'iPhoneSimulator'
    for bundle, identifier in ((app, bundle_id), (share, bundle_id + '.share')):
        info = plistlib.loads((bundle / 'Info.plist').read_bytes())
        require((info['CFBundleIdentifier'], info['CFBundleShortVersionString'], info['CFBundleVersion'])
                == (identifier, version, build), f'{bundle.name}: unexpected bundle ID or version.')
        require(platform in info['CFBundleSupportedPlatforms'] and set(info['UIDeviceFamily']) == {1, 2}
                and (bundle / 'PrivacyInfo.xcprivacy').is_file(), f'{identifier}: wrong platform or missing privacy manifest.')
        privacy = plistlib.loads((bundle / 'PrivacyInfo.xcprivacy').read_bytes())
        crash = {'NSPrivacyCollectedDataType': 'NSPrivacyCollectedDataTypeCrashData',
                 'NSPrivacyCollectedDataTypeLinked': False, 'NSPrivacyCollectedDataTypeTracking': False,
                 'NSPrivacyCollectedDataTypePurposes': ['NSPrivacyCollectedDataTypePurposeAppFunctionality']}
        require(privacy['NSPrivacyTracking'] is False and not privacy.get('NSPrivacyTrackingDomains')
                and privacy['NSPrivacyCollectedDataTypes'] == ([crash] if reporting and bundle == app else []),
                f'{identifier}: only a reporting-enabled main app may declare unlinked, non-tracking crash reports.')
        defaults = [item['NSPrivacyAccessedAPITypeReasons'] for item in privacy['NSPrivacyAccessedAPITypes']
                    if item['NSPrivacyAccessedAPIType'] == 'NSPrivacyAccessedAPICategoryUserDefaults']
        require(defaults == ([['CA92.1']] if bundle == app else []), f'{identifier}: unexpected preferences declaration.')
        expected = {app / 'Sentry.dll'} if reporting and bundle == app else set()
        require({p for p in bundle.rglob('*') if 'sentry' in p.name.lower()} == expected,
                f'{identifier}: unexpected crash reporting SDK.')
        add_only = 'NSPhotoLibraryAddUsageDescription'
        require(info.get(add_only) and 'NSPhotoLibraryUsageDescription' not in info,
                f'{identifier}: expected add-only Photos access.')
        for language in info['CFBundleLocalizations']:
            strings = plistlib.loads((bundle / f'{language}.lproj' / 'InfoPlist.strings').read_bytes())
            require(strings.get(add_only) and (language != 'en' or strings[add_only] == info[add_only]),
                    f'{identifier}: missing or inconsistent {language} Photos prompt.')
        if bundle == app:
            image_types = {'public.png', 'public.jpeg', 'org.webmproject.webp', 'public.heic', 'public.heif'}
            documents = info.get('CFBundleDocumentTypes', [])
            require(len(documents) == 1 and documents[0].get('CFBundleTypeRole') == 'Editor'
                    and documents[0].get('LSHandlerRank') == 'Alternate'
                    and set(documents[0].get('LSItemContentTypes', [])) == image_types
                    and info.get('LSSupportsOpeningDocumentsInPlace'), 'Expected an alternate still-image editor.')
            name = documents[0].get('CFBundleTypeName')
            require(isinstance(name, str) and name.strip(), 'Missing image document type name.')
        else:
            extension = info['NSExtension']
            require(extension['NSExtensionPointIdentifier'] == 'com.apple.share-services'
                    and extension['NSExtensionAttributes']['NSExtensionActivationRule']
                    == {'NSExtensionActivationSupportsImageWithMaxCount': 1}, 'Expected a one-image Share Extension.')
            require(not any(p.name in ('SkiaSharp.dll', 'libSkiaSharp.framework', 'Microsoft.Maui.dll', 'TinyClips.Photo.dll')
                            for p in share.rglob('*')), 'The Share Extension must not bundle the full editor.')
        if not store:
            # Simulator entitlements live in the executable, not the ad hoc signature.
            data = subprocess.check_output(['xcrun', 'segedit', bundle / info['CFBundleExecutable'],
                                            '-extract', '__TEXT', '__entitlements', '/dev/stdout'])
            check_inbox(plistlib.loads(data), identifier)
    if store:
        subprocess.run(['codesign', '--verify', '--deep', '--strict', app], check=True)
        team = check_signature(app, bundle_id, os.environ['MobileAppProfile'])
        share_team = check_signature(share, bundle_id + '.share', os.environ['MobileShareProfile'])
        require(team == share_team, 'App and Share Extension must be signed by the same team.')


if __name__ == '__main__':
    mode, path = sys.argv[1], Path(sys.argv[2])
    reporting = '--reporting' in sys.argv[3:]
    if mode == 'android':
        check_android(path, sys.argv[3], reporting)
    elif mode == 'simulator':
        check_ios(path, store=False, reporting=reporting)
    elif mode == 'store':
        with tempfile.TemporaryDirectory() as directory:
            subprocess.run(['ditto', '-x', '-k', path, directory], check=True)
            app, = (Path(directory) / 'Payload').glob('*.app')
            check_ios(app, store=True, reporting=reporting)
    else:
        raise SystemExit(f'Unknown package type: {mode}')
    print(f'Verified {mode}: {bundle_id} {version} ({build})')
