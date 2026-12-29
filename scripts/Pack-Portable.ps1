$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../artifacts").Path
$publish = (Resolve-Path "$root/app").Path
foreach ($name in 'PaperLoom.exe', 'Microsoft.UI.Xaml.dll', 'Assets/AppIcon.ico', 'PaperLoom.pri') {
    if (-not (Test-Path -LiteralPath (Join-Path $publish $name))) { throw "Missing $name" }
}
$files = Get-ChildItem -LiteralPath $publish -Recurse -File
foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($publish, $file.FullName)
    if ($relative -match '(?i)babeldoc|python|site-packages|\.venv|\.whl$|\.onnx$|\.py[cd]?$|(?:^|\\)(?:settings\.json|uv[xw]?\.exe|coreclr\.dll|clrjit\.dll|PaperLoom\.dll)$') {
        throw "Unexpected file in Native AOT payload: $relative"
    }
}
$zip = Join-Path $root 'PaperLoom-win-x64.zip'
$archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    foreach ($file in $files) {
        if ($file.Extension -in '.pdb', '.ipdb', '.iobj') { continue }
        $entry = [IO.Path]::GetRelativePath($publish, $file.FullName).Replace('\','/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry, 'Optimal')
    }
} finally { $archive.Dispose() }
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  PaperLoom-win-x64.zip" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
Write-Host "Portable ZIP SHA-256 $hash"
