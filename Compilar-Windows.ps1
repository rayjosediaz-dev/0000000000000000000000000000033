# Run in a Developer PowerShell for Visual Studio 2022, or a regular PowerShell.
# Requires VS2022 with Desktop development with C++, Windows SDK, and .NET 8 SDK.
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "Instala primero el SDK de .NET 8."
}
$sdks = & dotnet --list-sdks
if (-not ($sdks -match '^8\.0\.')) {
    throw "Se necesita el SDK de .NET 8."
}

$msbuild = Get-Command msbuild.exe -ErrorAction SilentlyContinue | Select-Object -First 1
if ($msbuild) {
    $msbuildPath = $msbuild.Source
} else {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    if (-not (Test-Path $vswhere)) {
        throw "Instala Visual Studio 2022 o Build Tools, incluyendo C++ y MSBuild."
    }
    $msbuildPath = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
    if (-not $msbuildPath) {
        throw "No se encontró MSBuild de Visual Studio."
    }
}

Write-Host "Ejecutando las pruebas del editor de huesos..."
& dotnet run --project "Tests\BoneEditorTests\BoneEditorTests.csproj" --configuration Release
if ($LASTEXITCODE -ne 0) { throw "Las pruebas fallaron." }

Write-Host "Compilando UABEA y sus plugins originales..."
& $msbuildPath "UABEAvalonia.sln" /m:1 /restore /p:Configuration=Release "/p:Platform=Any CPU" /p:PublishAot=false
if ($LASTEXITCODE -ne 0) { throw "La compilación falló." }

$output = Join-Path $PSScriptRoot "UABEAvalonia\bin\Release\net8.0"
$exe = Join-Path $output "UABEAvalonia.exe"
if (-not (Test-Path $exe)) { throw "No se encontró el ejecutable esperado." }
$required = @(
    "classdata.tpk",
    "plugins\TexturePlugin.dll",
    "plugins\TextAssetPlugin.dll",
    "plugins\AudioClipPlugin.dll",
    "plugins\FontPlugin.dll",
    "runtimes\win-x64\native\TexToolWrap.dll"
)
foreach ($file in $required) {
    if (-not (Test-Path (Join-Path $output $file))) { throw "Falta un componente original de UABEA: $file" }
}
Write-Host ""
Write-Host "Compilación completada: $exe" -ForegroundColor Green
Write-Host "Mantén la carpeta net8.0 completa junto al ejecutable."
