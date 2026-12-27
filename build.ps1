param(
  [Parameter(Mandatory=$true)][string]$Game,
  [string]$Loader=$Game,
  [string]$Csc
)
$ErrorActionPreference='Stop'
if (!$Csc) {
  $version = dotnet --version
  if ($LASTEXITCODE) { throw 'Install the .NET SDK or specify -Csc.' }
  $sdk = dotnet --list-sdks | Where-Object { $_.StartsWith("$version [") } | Select-Object -First 1
  if (!$sdk) { throw "Cannot locate .NET SDK $version. Specify -Csc." }
  $root = $sdk.Substring($version.Length + 2).TrimEnd(']')
  $Csc = Join-Path $root "$version/Roslyn/bincore/csc.dll"
}
foreach ($file in @($Csc, "$Game/TheBazaar_Data/Managed/TheBazaarRuntime.dll", "$Loader/BepInEx/core/BepInEx.dll", "$Loader/BepInEx/core/0Harmony.dll")) {
  if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Missing dependency: $file" }
}
$managed=Join-Path $Game 'TheBazaar_Data\Managed'
$out=Join-Path $PSScriptRoot 'build'
New-Item -ItemType Directory -Force $out | Out-Null
[string[]]$refs=@('mscorlib','System','System.Core','netstandard','System.Runtime','UnityEngine','UnityEngine.CoreModule','UnityEngine.UI','UnityEngine.UIModule','UnityEngine.IMGUIModule','UnityEngine.TextRenderingModule','UnityEngine.InputLegacyModule','Unity.InputSystem','UnityEngine.PhysicsModule','TheBazaarRuntime','BazaarGameClient','BazaarGameShared','BazaarBattleService','Unity.TextMeshPro','Newtonsoft.Json','FMODUnity') | ForEach-Object { "/r:$managed\$_.dll" }
$refs+="/r:$Loader\BepInEx\core\BepInEx.dll"
$refs+="/r:$Loader\BepInEx\core\0Harmony.dll"
[string[]]$src=(Get-ChildItem "$PSScriptRoot\src\*.cs").FullName
dotnet $Csc /nologo /target:library /langversion:latest /optimize+ /deterministic /nostdlib+ @refs "/out:$out\BazaarLensCN.dll" @src
if($LASTEXITCODE){throw "Plugin compilation failed"}
