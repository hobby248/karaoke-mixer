[CmdletBinding()]
param([switch]$Rust, [switch]$Test, [switch]$NoRestore)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $buildArgs = @('build','KaraokeMixer.sln','-c','Release')
    if ($NoRestore) { $buildArgs += '--no-restore' }
    dotnet @buildArgs
    if ($LASTEXITCODE) { throw 'Desktop build failed' }
    if ($Rust) {
        cargo build --locked --release --manifest-path native/pitch/Cargo.toml --target-dir native/pitch/target
        if ($LASTEXITCODE) { throw 'Native build failed' }
        foreach ($folder in 'src/KaraokeMixer.App','tests/KaraokeMixer.Tests') {
            Copy-Item -LiteralPath 'native/pitch/target/release/karaoke_pitch.dll' -Destination "$folder/bin/Release/net8.0-windows/" -Force
        }
    }
    if ($Test) {
        foreach ($suite in 'Tests','RemoteTests','TuningTests','UpdateTests') {
            dotnet run --project "tests/KaraokeMixer.$suite" -c Release --no-build
            if ($LASTEXITCODE) { throw "Failed: $suite" }
        }
    }
} finally { Pop-Location }
