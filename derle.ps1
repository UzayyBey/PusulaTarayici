Write-Host "1/2 - Pusula.exe derleniyor..." -ForegroundColor Cyan
Remove-Item -Recurse -Force ".\Release\App" -ErrorAction SilentlyContinue
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ".\Release\App"

if ($LASTEXITCODE -ne 0) {
    Write-Host "Derleme başarısız oldu!" -ForegroundColor Red
    exit 1
}

Write-Host "2/2 - Setup dosyası hazırlanıyor..." -ForegroundColor Cyan
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if ($iscc) {
    & $iscc "PusulaSetup.iss"
    Write-Host "`nTAMAMLANDI! Kurulum dosyası: .\Release\Pusula_Kurulum_v1.0.exe" -ForegroundColor Green
} else {
    Write-Host "`nPusula.exe hazır: .\Release\App\Pusula.exe" -ForegroundColor Green
    Write-Host "Setup (.exe) oluşturmak için Inno Setup 6 kurulu değil." -ForegroundColor Yellow
    Write-Host "Kurmak için PowerShell'de şunu çalıştırıp tekrar .\derle.ps1 yazabilirsiniz:" -ForegroundColor Yellow
    Write-Host "winget install JRSoftware.InnoSetup" -ForegroundColor White
}
