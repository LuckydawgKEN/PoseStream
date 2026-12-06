<#
  Make Mixamo skins readable by Blender.

  Mixamo serves skins as FBX 6.1 (binary version 6100), and Blender 5.1's
  importer only reads 7.1+. Unity reads 6.1 fine, so the GAME needs nothing --
  this is only for the Blender preview step (bvh_to_fbx.py --character).

  How: the Autodesk FBX SDK that ships with Unity's com.autodesk.fbx package
  reads the file and writes it back as FBX 7.7. A pure format re-save -- no
  scene rebuild -- so the rig, bone names and skinning come out unchanged.
  (Unity's FBX *Exporter* was tried first and is unsuitable: it writes the
  Hips as a plain node rather than a bone, and Blender then misreads the rig.)

  Runs a throwaway Unity project in %TEMP%; your game project is not touched.

  .\convert-skins.ps1                       # every .fbx in Skins\ -> Skins\Blender\
  .\convert-skins.ps1 -In D:\x -Out D:\y
#>
param(
    [string]$In    = "$PSScriptRoot\Skins",
    [string]$Out   = "$PSScriptRoot\Skins\Blender",
    [string]$Unity = "C:\Program Files\Unity\Hub\Editor\6000.3.22f1\Editor\Unity.exe"
)
$ErrorActionPreference = "Stop"
$proj = Join-Path $env:TEMP "PoseStreamFbxConvert"
New-Item -ItemType Directory -Force "$proj\Assets\Editor", "$proj\Packages", $Out | Out-Null

# Only the SDK bindings are needed, not the exporter.
# WriteAllText, not Set-Content: PowerShell 5.1's utf8 adds a BOM and Unity
# refuses a manifest that starts with one.
$utf8 = New-Object System.Text.UTF8Encoding($false)
[IO.File]::WriteAllText("$proj\Packages\manifest.json",
    '{ "dependencies": { "com.autodesk.fbx": "5.1.3" } }', $utf8)

@'
using System; using System.IO; using Autodesk.Fbx;
public static class SdkConvert {
  public static void Run() {
    var args = Environment.GetCommandLineArgs();
    string inDir = args[Array.IndexOf(args, "-in") + 1], outDir = args[Array.IndexOf(args, "-out") + 1];
    foreach (var f in Directory.GetFiles(inDir, "*.fbx")) {
      var mgr = FbxManager.Create();
      var ios = FbxIOSettings.Create(mgr, Globals.IOSROOT);
      ios.SetBoolProp(Globals.EXP_FBX_EMBEDDED, true);     // keep the textures
      mgr.SetIOSettings(ios);
      var imp = FbxImporter.Create(mgr, "");
      var scene = FbxScene.Create(mgr, "s");
      bool okI = imp.Initialize(f, -1, ios) && imp.Import(scene);
      imp.Destroy();
      string o = Path.Combine(outDir, Path.GetFileName(f));
      var exp = FbxExporter.Create(mgr, "");
      int fmt = mgr.GetIOPluginRegistry().FindWriterIDByDescription("FBX binary (*.fbx)");
      bool okE = okI && exp.Initialize(o, fmt, ios) && exp.Export(scene);
      exp.Destroy(); mgr.Destroy();
      Console.WriteLine("###SKIN### " + Path.GetFileName(f) + (okE ? "  ok" : "  FAILED"));
    }
  }
}
'@ | ForEach-Object { [IO.File]::WriteAllText("$proj\Assets\Editor\SdkConvert.cs", $_, $utf8) }

$log = "$proj\convert.log"
# Reading a skin makes the SDK unpack its embedded textures into <name>.fbm
# beside it. The converted copy embeds them again, so remove only the folders
# this run created.
$fbmBefore = @(Get-ChildItem $In -Directory -Filter *.fbm -ErrorAction SilentlyContinue | ForEach-Object FullName)
& $Unity -batchmode -nographics -quit -projectPath $proj -executeMethod SdkConvert.Run `
    -in (Resolve-Path $In).Path -out (Resolve-Path $Out).Path -logFile $log | Out-Null
$lines = Select-String -Path $log -Pattern "###SKIN###|error CS" | ForEach-Object { $_.Line -replace "###SKIN### ", "" }
Get-ChildItem $In -Directory -Filter *.fbm -ErrorAction SilentlyContinue |
    Where-Object { $fbmBefore -notcontains $_.FullName } |
    Remove-Item -Recurse -Force
if (-not $lines) { Write-Error "Unity produced no output - see $log" }
$lines
"Blender-ready copies in $Out"
