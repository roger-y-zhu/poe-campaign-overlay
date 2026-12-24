# Builds PoECampaignGuide.exe with the C# compiler that ships with Windows. -Test runs the tests.
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'build'
New-Item -ItemType Directory -Force $out | Out-Null

# guide data: minified and deflated
Add-Type -AssemblyName System.Web.Extensions
$resources = foreach ($name in 'poe1', 'poe2', 'areas_poe1', 'areas_poe2') {
    $text = [IO.File]::ReadAllText("$root/guides/$name.json")
    $text = [regex]::Replace($text, '("(?:\\.|[^"\\])*")|\s+', '$1')
    $bytes = [Text.Encoding]::UTF8.GetBytes($text)
    $file = [IO.File]::Create("$out/$name.bin")
    $zip = [IO.Compression.DeflateStream]::new($file, [IO.Compression.CompressionLevel]::Optimal)
    $zip.Write($bytes, 0, $bytes.Length)
    $zip.Dispose(); $file.Dispose()
    "/resource:$out\$name.bin,$name.json"
}
$resources += "/resource:$root\src\icons.png,icons.png", "/resource:$root\src\icons.txt,icons.txt"

$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$common = '/nologo', '/optimize+', '/utf8output', '/codepage:65001', '/r:System.Web.Extensions.dll'
if ($Test) {
    & $csc @common /target:exe "/out:$out\test.exe" @resources "$root\src\Guide.cs" "$root\src\Test.cs"
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
    & "$out/test.exe"
    exit $LASTEXITCODE
}
& $csc @common /target:winexe "/out:$root\PoECampaignGuide.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    @resources "$root\src\Guide.cs" "$root\src\Overlay.cs"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
'{0:N0} bytes: PoECampaignGuide.exe' -f (Get-Item "$root/PoECampaignGuide.exe").Length
