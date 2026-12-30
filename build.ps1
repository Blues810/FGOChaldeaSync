$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "找不到 .NET Framework C# 編譯器: $csc"
}

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcFiles = @(
    (Join-Path $scriptDir "Program.cs"),
    (Join-Path $scriptDir "MainForm.cs"),
    (Join-Path $scriptDir "ExporterCore.cs"),
    (Join-Path $scriptDir "LocalMitmProxy.cs")
)
$ico = Join-Path $scriptDir "app.ico"
$snk = Join-Path $scriptDir "FGOChaldeaSync_private.snk"
$out = Join-Path $scriptDir "FGOChaldeaSync.exe"

$extraArgs = @()
if (Test-Path $ico) {
    $extraArgs += "/win32icon:$ico"
}
if (Test-Path $snk) {
    $extraArgs += "/keyfile:$snk"
}

& $csc /nologo /target:winexe /optimize+ /platform:anycpu /utf8output `
    @extraArgs `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Web.Extensions.dll `
    /out:$out @srcFiles

if ($LASTEXITCODE -ne 0) {
    throw "編譯失敗 (ExitCode=$LASTEXITCODE)"
}
Write-Host "編譯成功 (Windows GUI): $out" -ForegroundColor Green

$sha256 = (Get-FileHash -Path $out -Algorithm SHA256).Hash
Write-Host "SHA-256 (FGOChaldeaSync.exe): $sha256" -ForegroundColor Cyan
