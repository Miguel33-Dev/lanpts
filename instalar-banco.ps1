# Instala o banco novo do LanePets no lugar onde o app procura no Windows:
#   %LOCALAPPDATA%\LanePets\lanepets.db
# Se ja existir um banco la, ele e renomeado (backup) antes - nada e apagado.
# Uso: feche o LanePets (Ctrl+C no dotnet run) e rode este script na pasta onde ele esta.

$ErrorActionPreference = "Stop"
$origem  = Join-Path $PSScriptRoot "lanepets.db"
$pasta   = Join-Path $env:LOCALAPPDATA "LanePets"
$destino = Join-Path $pasta "lanepets.db"

if (-not (Test-Path $origem)) { throw "lanepets.db nao encontrado ao lado deste script." }
New-Item -ItemType Directory -Force -Path $pasta | Out-Null

if (Test-Path $destino) {
    $stamp = Get-Date -Format "yyyyMMdd-HHmmss"
    Rename-Item $destino "lanepets.antigo-$stamp.db"
    foreach ($ext in "-wal", "-shm") { if (Test-Path "$destino$ext") { Remove-Item "$destino$ext" } }
    Write-Host "Banco antigo guardado como lanepets.antigo-$stamp.db"
}

Copy-Item $origem $destino
Write-Host "Banco instalado em $destino"
Write-Host "Agora rode 'dotnet run --launch-profile LanePets' na pasta do projeto."
