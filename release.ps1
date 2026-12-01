$gitTag = git describe --tags --abbrev=0 2>$null

if ($gitTag) {

    $version = $gitTag -replace '^[vV]', ''
    Write-Host "Found Git tag: $gitTag. Publishing with version $version..." -ForegroundColor Green
} else {
    # Fallback to default version if no tag exists
    $version = "1.0.0"
    Write-Host "No Git tag found. Using fallback version: $version" -ForegroundColor Yellow
}

dotnet publish -c Release -r win-x64 `
    -p:Version=$version `
    -p:AssemblyVersion=$version `
    -p:FileVersion=$version

Write-Host "Publish completed! Version set to: $version" -ForegroundColor Cyan