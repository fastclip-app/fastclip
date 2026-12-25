# Сборка FastClip: оба exe машинным кодом (NativeAOT) в папку app
param([string]$To, [string]$Version)   # другая папка вместо app; номер версии по умолчанию в src/Directory.Build.props
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot; $out = if ($To) { $To } else { Join-Path $root 'app' }; $tmp = Join-Path $env:TEMP 'fastclip-publish'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = 1
$env:PATH = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer;$env:PATH"   # vswhere нужен компоновщику
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
foreach ($p in 'UI', 'Agent') {
    $v = if ($Version) { "-p:Version=$Version" }
    dotnet publish "$root\src\$p" -c Release -v q -nologo $v -o "$tmp"
    if ($LASTEXITCODE) { throw "Сборка $p не удалась" }
}
# языки интерфейса WinUI: оставляем русский и английский
Get-ChildItem $tmp -Directory | ? { $_.Name -match '^[a-z]{2,3}(-|$)' -and $_.Name -notin 'ru-RU', 'en-us' } | Remove-Item -Recurse -Force
Get-ChildItem $tmp -Filter *.pdb | Remove-Item -Force
foreach ($f in 'FastClip.exe', 'FastClip.UI.exe', 'e_sqlite3.dll', 'resources.pri') { if (!(Test-Path "$tmp\$f")) { throw "Нет файла $f" } }
# работающая программа останавливается только на время замены файлов
$run = [bool](Get-Process FastClip -ErrorAction SilentlyContinue | ? { $_.Path -like "$out\*" })
if ($run) { $q = Start-Process "$out\FastClip.exe" -ArgumentList '--quit' -Wait -PassThru; if ($q.ExitCode) { throw 'FastClip не закрылся' }; Start-Sleep -Milliseconds 500 }
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item $tmp $out -Recurse
Remove-Item $tmp -Recurse -Force
if ($run) { explorer.exe "$out\FastClip.exe" }
"Готово: $out, {0:N0} МБ" -f ((Get-ChildItem $out -Recurse -File | measure Length -Sum).Sum / 1MB)
