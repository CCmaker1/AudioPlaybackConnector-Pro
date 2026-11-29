$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fx = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$winmd = 'C:\Windows\System32\WinMetadata'
$outDir = Join-Path $root 'dist'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$outExe = Join-Path $outDir 'AudioPlaybackConnector64.exe'

& $csc /nologo /target:winexe /platform:x64 /optimize+ `
  /win32icon:"$root\src\AudioPlaybackConnector.ico" `
  /win32manifest:"$root\src\app.manifest" `
  /r:"$fx\System.dll" `
  /r:"$fx\System.Core.dll" `
  /r:"$fx\System.Drawing.dll" `
  /r:"$fx\System.Windows.Forms.dll" `
  /r:"$fx\System.Runtime.Serialization.dll" `
  /r:"$fx\System.Xml.dll" `
  /r:"$fx\System.Runtime.dll" `
  /r:"$fx\System.Runtime.InteropServices.WindowsRuntime.dll" `
  /r:"$winmd\Windows.Foundation.winmd" `
  /r:"$winmd\Windows.Devices.winmd" `
  /r:"$winmd\Windows.Media.winmd" `
  /out:$outExe `
  "$root\src\Program.cs" `
  "$root\src\AppSettings.cs" `
  "$root\src\NativeAudio.cs" `
  "$root\src\BluetoothAudioManager.cs" `
  "$root\src\TrayFlyoutForm.cs"

if ($LASTEXITCODE -ne 0) {
  throw "Compilation failed with exit code $LASTEXITCODE"
}
Write-Host "Built successfully: $outExe"
Get-Item $outExe | Select-Object FullName, Length, LastWriteTime
