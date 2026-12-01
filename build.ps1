# Compila MineHub (sale en out\MineHub.exe)
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$wm = 'C:\Windows\System32\WinMetadata'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force out | Out-Null
& "$fw\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /platform:x64 /win32icon:MineHub.ico /out:out\MineHub.exe `
  "/r:$fw\WPF\PresentationFramework.dll" "/r:$fw\WPF\PresentationCore.dll" "/r:$fw\WPF\WindowsBase.dll" "/r:$fw\System.Xaml.dll" `
  "/r:System.Windows.Forms.dll" "/r:System.Drawing.dll" "/r:System.Web.Extensions.dll" "/r:Microsoft.VisualBasic.dll" `
  "/r:$fw\System.Runtime.dll" "/r:$fw\System.Runtime.InteropServices.WindowsRuntime.dll" "/r:$wm\Windows.Foundation.winmd" "/r:$wm\Windows.Media.winmd" "/r:$wm\Windows.Devices.winmd" "/r:$wm\Windows.Storage.winmd" `
  KnobMixer.cs Spotify.cs Bluetooth.cs BtPair.cs Panels.cs
