param([switch]$Check)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot
$testProject = Join-Path $projectRoot 'tests/TalentPipeline.Api.Tests/TalentPipeline.Api.Tests.csproj'
$webRoot = Join-Path $projectRoot 'webApp'
$client = Join-Path $webRoot 'src/app/api.generated.ts'
$contract = Join-Path ([IO.Path]::GetTempPath()) "talent-openapi-$([guid]::NewGuid()).json"
$generated = Join-Path ([IO.Path]::GetTempPath()) "talent-client-$([guid]::NewGuid()).ts"
$originalOutput = $env:TALENT_CONTRACT_OUTPUT

try {
    $env:TALENT_CONTRACT_OUTPUT = $contract
    & dotnet test $testProject --filter 'FullyQualifiedName~OpenApiTests'
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $contract)) {
        throw 'Could not export the current API contract.'
    }

    Push-Location -LiteralPath $webRoot
    try {
        & npm.cmd exec --offline -- nswag run nswag/client.nswag "/variables:Contract=$contract,Output=$generated"
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $generated)) {
            throw 'NSwag failed to generate the Angular client. Run npm ci in webApp before generating.'
        }
    } finally {
        Pop-Location
    }

    $content = ((Get-Content -LiteralPath $generated -Raw) -replace "\r\n", "`n").TrimEnd([char]10) + "`n"
    if ($Check) {
        if (-not (Test-Path -LiteralPath $client) -or
            ((Get-Content -LiteralPath $client -Raw) -replace "\r\n", "`n") -cne $content) {
            throw 'The Angular client differs from the API contract. Run scripts/Update-PilotClient.ps1.'
        }
        Write-Output 'The Angular client matches the API contract.'
    } else {
        [IO.File]::WriteAllText($client, $content)
    }
} finally {
    $env:TALENT_CONTRACT_OUTPUT = $originalOutput
    foreach ($file in @($contract, $generated)) {
        if (Test-Path -LiteralPath $file) {
            Remove-Item -LiteralPath $file
        }
    }
}
