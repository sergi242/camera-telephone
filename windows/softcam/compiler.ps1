# Compile la webcam virtuelle à partir de Softcam (licence MIT, github.com/tshino/softcam),
# renommée pour ne pas entrer en conflit avec un autre logiciel qui l'utilise.
# Sortie : windows\build\softcam\{x64,x86}\softcam.dll
$ErrorActionPreference = 'Stop'
$commit = 'afb424c2415b04da627fa1a7b4706575c2ba3010'  # v1.8.1
$build = Join-Path $PSScriptRoot '..\build'
$source = Join-Path $build 'softcam-source'
$out = Join-Path $build 'softcam'
New-Item -ItemType Directory -Force $source, "$out\x64", "$out\x86" | Out-Null

git -C $source init -q
git -C $source fetch -q --depth 1 https://github.com/tshino/softcam.git $commit
if ($LASTEXITCODE) { throw 'Téléchargement de Softcam impossible' }
git -C $source checkout -q -f $commit

function Edit-Source($file, $old, $new) {
    $path = Join-Path $source $file
    $text = [IO.File]::ReadAllText($path)
    if (-not $text.Contains($old)) { throw "Texte introuvable dans ${file} : $old" }
    [IO.File]::WriteAllText($path, $text.Replace($old, $new))
}
Edit-Source 'src\softcam\softcam.cpp' 'L"DirectShow Softcam"' 'L"Camera Telephone"'
# Identifiant propre à ce logiciel : {7B1D3C52-94E6-4F0B-A2C8-5D9E61F3A074}
Edit-Source 'src\softcam\softcam.cpp' '0xaef3b972, 0x5fa5, 0x4647, 0x95, 0x71, 0x35, 0x8e, 0xb4, 0x72, 0xbc, 0x9e' '0x7b1d3c52, 0x94e6, 0x4f0b, 0xa2, 0xc8, 0x5d, 0x9e, 0x61, 0xf3, 0xa0, 0x74'
Edit-Source 'src\softcam\softcam.cpp' '{AEF3B972-5FA5-4647-9571-358EB472BC9E}' '{7B1D3C52-94E6-4F0B-A2C8-5D9E61F3A074}'
Edit-Source 'src\softcamcore\FrameBuffer.cpp' '"DirectShow Softcam/NamedMutex"' '"Camera Telephone/NamedMutex"'
Edit-Source 'src\softcamcore\FrameBuffer.cpp' '"DirectShow Softcam/SharedMemory"' '"Camera Telephone/SharedMemory"'

$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $vs) { throw 'Visual Studio (C++) est requis' }
$env:_CL_ = '/MT'  # aucune dépendance au runtime Visual C++
foreach ($target in @(@('x64', 'x64'), @('Win32', 'x86'))) {
    # OutDir commun : softcam.dll est liée aux bibliothèques des deux autres projets.
    & $vs "$source\src\softcam\softcam.vcxproj" /nologo /v:minimal /m /p:Configuration=Release "/p:Platform=$($target[0])" "/p:SolutionDir=$source\"
    if ($LASTEXITCODE) { throw "Compilation $($target[0]) échouée" }
    $dll = Get-ChildItem $source -Recurse -Filter softcam.dll | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    Copy-Item $dll.FullName "$out\$($target[1])\softcam.dll"
}
Copy-Item "$source\LICENSE" "$out\LICENCE-softcam.txt"
