param([ValidateRange(1, 65535)][int]$Port = 5180)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot
$webRoot = Join-Path $projectRoot 'webApp'
$apiProject = Join-Path $projectRoot 'src/TalentPipeline.Api/TalentPipeline.Api.csproj'

& npm.cmd --prefix $webRoot run build
if ($LASTEXITCODE -ne 0) { throw 'The Angular build failed.' }

& dotnet run --project $apiProject --no-launch-profile -- --urls "https://localhost:$Port" --Pilot:SpaPath "../../webApp/dist/talent-pipeline/browser"
if ($LASTEXITCODE -ne 0) { throw 'The pilot could not start.' }
