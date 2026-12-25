# Выпуск: установщик и переносная версия в папке dist
param([string]$Version)
$ErrorActionPreference = 'Stop'
if (!$Version) { $Version = ([xml](Get-Content "$PSScriptRoot\src\Directory.Build.props")).Project.PropertyGroup.Version }
$root = $PSScriptRoot; $dist = Join-Path $root 'dist'; $stage = Join-Path $dist 'stage'
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" | ? { Test-Path $_ } | select -First 1
if (!$iscc) { throw 'Нужен Inno Setup 6: https://jrsoftware.org/isinfo.php' }
Remove-Item $dist -Recurse -Force -ErrorAction SilentlyContinue
New-Item $dist -ItemType Directory | Out-Null
& "$root\build.ps1" -To $stage -Version $Version
Copy-Item "$root\LICENSE", "$root\NOTICE.md" $stage

& $iscc /Qp "/DAppVer=$Version" "$root\installer\FastClip.iss"
if ($LASTEXITCODE) { throw 'Установщик не собрался' }

# переносная версия: из-за portable.txt история лежит в папке data рядом с программой
$port = Join-Path $dist 'FastClip'
Copy-Item $stage $port -Recurse
Set-Content "$port\portable.txt" 'Переносная версия: история хранится в папке data рядом с программой. Удалите этот файл, чтобы хранить её в профиле пользователя.' -Encoding UTF8
Compress-Archive $port "$dist\FastClip-$Version-portable.zip"
Remove-Item $port, $stage -Recurse -Force
Get-ChildItem $dist -File | % { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name } | Set-Content "$dist\SHA256.txt" -Encoding ASCII
Get-ChildItem $dist -File | % { '{0,10:N0} КБ  {1}' -f ($_.Length / 1KB), $_.Name }
