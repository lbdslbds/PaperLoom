$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../artifacts").Path
$publish = (Resolve-Path "$root/app").Path
foreach ($name in 'PaperLoom.exe', 'Microsoft.UI.Xaml.dll', 'Assets/AppIcon.ico', 'PaperLoom.pri') {
    if (-not (Test-Path -LiteralPath (Join-Path $publish $name))) { throw "Missing $name" }
}
foreach ($scale in 100, 125, 150, 200, 250, 300, 400) {
    $icon = Join-Path $publish "Assets/TitleBar.scale-$scale.png"
    $bytes = [IO.File]::ReadAllBytes($icon)
    $size = 16 * $scale / 100
    if ([BitConverter]::ToString($bytes, 0, 8) -ne '89-50-4E-47-0D-0A-1A-0A' -or
        [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($bytes, 16)) -ne $size -or
        [Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($bytes, 20)) -ne $size) {
        throw "Expected a ${size}x${size} PNG at $icon"
    }
}
$files = Get-ChildItem -LiteralPath $publish -Recurse -File
$allowed = '.exe', '.dll', '.winmd', '.mui', '.pri', '.html', '.png', '.ico', '.pdb', '.ipdb', '.iobj'
foreach ($file in $files) {
    $relative = [IO.Path]::GetRelativePath($publish, $file.FullName)
    if ($file.Extension -notin $allowed -or
        $relative -match '(?i)babeldoc|python|site-packages|\.venv|openvino|minicpm|tokenizer|(?:^|\\)(?:models?|glossaries)(?:\\|$)|(?:^|\\)(?:uv[xw]?\.exe|coreclr\.dll|clrjit\.dll|PaperLoom\.dll)$') {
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
