# Testleri çalıştırır ve tek dosyalık kurulum programını artifacts klasörüne üretir.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
dotnet run --project tests/CFPublish.Tests
if ($LASTEXITCODE) { throw 'Testler başarısız.' }
dotnet publish src/CFPublish -c Release -r win-x64 -p:PublishSingleFile=true -o artifacts/publish
if ($LASTEXITCODE) { throw 'Derleme başarısız.' }
Copy-Item artifacts/publish/CFPublish.exe artifacts/CFPublish-Kurulum.exe -Force
Get-FileHash artifacts/CFPublish-Kurulum.exe -Algorithm SHA256 | Format-List
