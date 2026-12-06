"""Build the offline installer using the Windows Installer API and MakeCab."""

import ctypes as win
from pathlib import Path
import os
import shutil
import subprocess
import sys
import tempfile
import uuid


ROOT = Path(__file__).resolve().parents[1]
PRODUCT = "{71821974-15F3-4D47-A54D-2CAFD61829D2}"
UPGRADE = "{E5BAAD45-162E-4231-A5AD-50322D233D66}"
VERSION = "1.0.0"
FILES = (
    ("AppExe", "MotionPhoto.exe", "MOTION~1.EXE"),
    ("FFmpegExe", "ffmpeg.exe", "ffmpeg.exe"),
    ("FFprobeExe", "ffprobe.exe", "ffprobe.exe"),
    ("FFmpegLicense", "FFmpeg-LICENSE.txt", "FFLICE~1.TXT"),
    ("FFmpegReadme", "FFmpeg-README.txt", "FFREAD~1.TXT"),
    ("FFmpegBuild", "FFmpeg-Build.txt", "FFBUIL~1.TXT"),
)


def api(name, *arguments, result=win.c_uint):
    function = getattr(win.WinDLL("msi"), name)
    function.argtypes = arguments
    function.restype = result
    return function


UINT, INT, TEXT, HANDLE = win.c_uint, win.c_int, win.c_wchar_p, win.c_uint
HANDLE_OUT = win.POINTER(HANDLE)


def checked(function, *arguments):
    code = function(*arguments)
    if code:
        raise OSError(f"{function.__name__} returned Windows Installer error {code}")


class Database:
    def __init__(self, path, work):
        self.handle = HANDLE()
        self.work = work
        checked(api("MsiOpenDatabaseW", TEXT, win.c_void_p, HANDLE_OUT), str(path), 3, win.byref(self.handle))

    def close(self):
        api("MsiCloseHandle", HANDLE)(self.handle)

    def table(self, name, columns, types, keys, rows):
        path = self.work / (name + ".idt")
        with path.open("w", encoding="ascii", newline="") as out:
            for row in (columns.split(), types.split(), (name, *keys.split()), *rows):
                out.write("\t".join(map(str, row)) + "\r\n")
        checked(api("MsiDatabaseImportW", HANDLE, TEXT, TEXT), self.handle, str(self.work), path.name)

    def embed_cabinet(self, cabinet):
        view = HANDLE()
        checked(api("MsiDatabaseOpenViewW", HANDLE, TEXT, HANDLE_OUT), self.handle,
                "INSERT INTO `_Streams` (`Name`, `Data`) VALUES (?, ?)", win.byref(view))
        record = api("MsiCreateRecord", UINT, result=HANDLE)(2)
        try:
            checked(api("MsiRecordSetStringW", HANDLE, UINT, TEXT), record, 1, cabinet.name)
            checked(api("MsiRecordSetStreamW", HANDLE, UINT, TEXT), record, 2, str(cabinet))
            checked(api("MsiViewExecute", HANDLE, HANDLE), view, record)
        finally:
            api("MsiCloseHandle", HANDLE)(record)
            api("MsiCloseHandle", HANDLE)(view)

    def summary(self):
        summary = HANDLE()
        checked(api("MsiGetSummaryInformationW", HANDLE, TEXT, UINT, HANDLE_OUT), self.handle,
                None, 12, win.byref(summary))
        try:
            set_value = api("MsiSummaryInfoSetPropertyW", HANDLE, UINT, UINT, INT, win.c_void_p, TEXT)
            for index, value in {2: "Installation Database", 3: "MotionPhoto", 4: "MotionPhoto",
                                 7: "x64;1033", 9: "{" + str(uuid.uuid4()).upper() + "}",
                                 14: 200, 15: 10, 19: 2}.items():
                checked(set_value, summary, index, 3 if isinstance(value, int) else 30,
                        value if isinstance(value, int) else 0, None, value if isinstance(value, str) else None)
            checked(api("MsiSummaryInfoPersist", HANDLE), summary)
        finally:
            api("MsiCloseHandle", HANDLE)(summary)


def write_tables(db, stage):
    db.table("Property", "Property Value", "s72 l0", "Property", (
        ("ProductCode", PRODUCT), ("UpgradeCode", UPGRADE), ("ProductVersion", VERSION),
        ("ProductName", "MotionPhoto"), ("Manufacturer", "MotionPhoto"), ("ProductLanguage", "1033"),
        ("ARPNOMODIFY", "1"), ("SecureCustomProperties", "INSTALLFOLDER"), ("DefaultUIFont", "Body"),
    ))
    db.table("Directory", "Directory Directory_Parent DefaultDir", "s72 S72 l255", "Directory", (
        ("TARGETDIR", "", "SourceDir"), ("LocalAppDataFolder", "TARGETDIR", "."),
        ("UserPrograms", "LocalAppDataFolder", "Programs"), ("INSTALLFOLDER", "UserPrograms", "MotionPhoto"),
        ("ProgramMenuFolder", "TARGETDIR", "."),
    ))
    db.table("Feature", "Feature Feature_Parent Title Description Display Level Directory_ Attributes",
             "s38 S38 L64 L255 I2 i2 S72 i2", "Feature", (
        ("Main", "", "MotionPhoto", "MotionPhoto and offline video tools", 1, 1, "INSTALLFOLDER", 0),
    ))
    db.table("Component", "Component ComponentId Directory_ Attributes Condition KeyPath", "s72 S38 s72 i2 S255 S72",
             "Component", (("App", "{61AEB653-C7BC-4828-A824-96B460E8DCEB}", "INSTALLFOLDER", 260, "", "InstalledKey"),))
    db.table("FeatureComponents", "Feature_ Component_", "s38 s72", "Feature_ Component_", (("Main", "App"),))
    db.table("File", "File Component_ FileName FileSize Version Language Attributes Sequence",
             "s72 s72 l255 i4 S72 S20 I2 i2", "File", (
        (key, "App", name if name == short else short + "|" + name, (stage / name).stat().st_size, "", "", 16896, index)
        for index, (key, name, short) in enumerate(FILES, 1)
    ))
    db.table("Media", "DiskId LastSequence DiskPrompt Cabinet VolumeLabel Source", "i2 i2 L64 S255 S32 S72", "DiskId",
             ((1, len(FILES), "", "#MotionPhoto.cab", "", ""),))
    db.table("Registry", "Registry Root Key Name Value Component_", "s72 i2 l255 L255 L0 s72", "Registry", (
        ("InstalledKey", 1, r"Software\MotionPhoto", "InstallPath", "[INSTALLFOLDER]", "App"),
    ))
    db.table("AppSearch", "Property Signature_", "s72 s72", "Property Signature_", (
        ("INSTALLFOLDER", "PreviousInstallPath"),
    ))
    db.table("RegLocator", "Signature_ Root Key Name Type", "s72 i2 s255 S255 I2", "Signature_", (
        ("PreviousInstallPath", 1, r"Software\MotionPhoto", "InstallPath", 18),
    ))
    db.table("Signature", "Signature FileName MinVersion MaxVersion MinSize MaxSize MinDate MaxDate Languages",
             "s72 s255 S20 S20 I4 I4 I4 I4 S255", "Signature", ())
    db.table("Shortcut", "Shortcut Directory_ Name Component_ Target Arguments Description Hotkey Icon_ IconIndex ShowCmd WkDir",
             "s72 s72 l128 s72 s72 S255 L255 I2 S72 I2 I2 S72", "Shortcut", (
        ("StartMotionPhoto", "ProgramMenuFolder", "MOTION~1|MotionPhoto", "App", "[#AppExe]", "",
         "Split video into Motion Photos", "", "", "", 1, "INSTALLFOLDER"),
    ))
    table = "Action Condition Sequence", "s72 S255 I2", "Action"
    costing = [("CostInitialize", "", 800), ("FileCost", "", 900), ("CostFinalize", "", 1000)]
    search = ("AppSearch", "Installed", 400)
    db.table("InstallExecuteSequence", *table, [search, *costing, *((action, "", order) for action, order in (
        ("InstallValidate", 1400), ("InstallInitialize", 1500), ("ProcessComponents", 1600),
        ("UnpublishFeatures", 1800), ("RemoveRegistryValues", 2600), ("RemoveShortcuts", 3200),
        ("RemoveFiles", 3500), ("InstallFiles", 4000), ("CreateShortcuts", 4500), ("WriteRegistryValues", 5000),
        ("RegisterUser", 6000), ("RegisterProduct", 6100), ("PublishFeatures", 6300),
        ("PublishProduct", 6400), ("InstallFinalize", 6600),
    ))])
    db.table("InstallUISequence", *table, [search, *costing, ("Welcome", "NOT Installed", 1200), ("ExecuteAction", "", 1300)])
    db.table("AdminExecuteSequence", *table, [*costing, ("InstallValidate", "", 1400),
        ("InstallInitialize", "", 1500), ("InstallAdminPackage", "", 3900), ("InstallFiles", "", 4000),
        ("InstallFinalize", "", 6600)])
    db.table("Dialog", "Dialog HCentering VCentering Width Height Attributes Title Control_First Control_Default Control_Cancel",
             "s72 i2 i2 i2 i2 i4 L128 s50 S50 S50", "Dialog", (
        ("Welcome", 50, 50, 290, 121, 3, "MotionPhoto Setup", "Install", "Install", "Cancel"),
    ))
    db.table("Control", "Dialog_ Control Type X Y Width Height Attributes Property Text Control_Next Help",
             "s72 s50 s20 i2 i2 i2 i2 i4 S50 L0 S50 L50", "Dialog_ Control", (
        ("Welcome", "Heading", "Text", 15, 12, 258, 19, 3, "", "{\\Heading}Install MotionPhoto", "", ""),
        ("Welcome", "Details", "Text", 15, 36, 258, 34, 3, "",
         "The app and its video tools will be installed for your Windows account. No separate FFmpeg download is needed.", "", ""),
        ("Welcome", "Install", "PushButton", 164, 92, 52, 16, 3, "", "Install", "Cancel", ""),
        ("Welcome", "Cancel", "PushButton", 222, 92, 52, 16, 3, "", "Cancel", "Install", ""),
    ))
    db.table("ControlEvent", "Dialog_ Control_ Event Argument Condition Ordering", "s72 s50 s50 l255 S255 I2",
             "Dialog_ Control_ Event Argument Condition", (
        ("Welcome", "Install", "EndDialog", "Return", "1", 1), ("Welcome", "Cancel", "EndDialog", "Exit", "1", 1),
    ))
    db.table("TextStyle", "TextStyle FaceName Size Color StyleBits", "s72 l32 i2 I4 I2", "TextStyle",
             (("Body", "Segoe UI", 9, "", 0), ("Heading", "Segoe UI", 13, "", 1)))


def package(stage, output):
    with tempfile.TemporaryDirectory(prefix="msi-db-", dir=stage) as content:
        work = Path(content)
        pending = work / output.name
        database = Database(pending, work)
        try:
            write_tables(database, stage)
            database.embed_cabinet(stage / "MotionPhoto.cab")
            database.summary()
            checked(api("MsiDatabaseCommit", HANDLE), database.handle)
        finally:
            database.close()
        with tempfile.NamedTemporaryFile(prefix="motionphoto-", suffix=".msi", dir=output.parent, delete=False) as published:
            published_path = Path(published.name)
        try:
            # Copy out of the private temporary directory so the published installer inherits the output directory ACL.
            shutil.copyfile(pending, published_path)
            os.replace(published_path, output)
        finally:
            published_path.unlink(missing_ok=True)


def build(ffmpeg_root, output):
    with tempfile.TemporaryDirectory(prefix="motionphoto-package-", dir=ROOT) as content:
        stage = Path(content)
        powershell = Path(os.environ["WINDIR"]) / "System32/WindowsPowerShell/v1.0/powershell.exe"
        subprocess.run([str(powershell), "-NoProfile", "-File", str(ROOT / "build.ps1"),
                        "-OutputPath", str(stage / "MotionPhoto.exe")], check=True)
        for name in ("ffmpeg.exe", "ffprobe.exe"):
            shutil.copyfile(ffmpeg_root / "bin" / name, stage / name)
        shutil.copyfile(ffmpeg_root / "LICENSE", stage / "FFmpeg-LICENSE.txt")
        shutil.copyfile(ffmpeg_root / "README.txt", stage / "FFmpeg-README.txt")
        (stage / "FFmpeg-Build.txt").write_bytes(subprocess.check_output([str(stage / "ffmpeg.exe"), "-version"]))
        (stage / "files.ddf").write_text("\n".join((
            ".OPTION EXPLICIT", ".Set CabinetNameTemplate=MotionPhoto.cab", ".Set DiskDirectoryTemplate=.",
            ".Set DiskDirectory1=.", ".Set MaxDiskSize=0", ".Set Cabinet=on", ".Set Compress=on", ".Set CompressionType=MSZIP",
            *(name + " " + key for key, name, _ in FILES), "",
        )), encoding="ascii")
        cab = subprocess.run(["makecab.exe", "/V0", "/F", "files.ddf"], cwd=stage, capture_output=True)
        if cab.returncode:
            sys.stderr.buffer.write(cab.stdout + cab.stderr)
            cab.check_returncode()
        package(stage, output)


if __name__ == "__main__":
    if len(sys.argv) != 2:
        sys.exit("Usage: python packaging/build_msi.py <FFmpeg package folder containing bin, LICENSE and README.txt>")
    output = ROOT / "MotionPhoto-Setup-x64.msi"
    build(Path(sys.argv[1]).resolve(), output)
    print(output)
