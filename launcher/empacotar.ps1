# Monta port\dist\Star Ocean 5 (launcher + motor) e port\dist\motor-win64.zip (para a release no GitHub).
# Nenhum arquivo do jogo entra no pacote. Dados do jogador que ja estejam em dist sao mantidos.
param([string]$Dist)
$ErrorActionPreference = 'Stop'
$port = Split-Path $PSScriptRoot -Parent
$versao = '0.22.5-so5.1'; $projeto = 'LUUKASR1/so5-launcher'
$dist = if ($Dist) { $Dist } else { Join-Path $port 'dist' }; $app = Join-Path $dist 'Star Ocean 5'; $motor = Join-Path $app 'motor'
New-Item -ItemType Directory -Force $motor, "$app\licencas" | Out-Null

& "$PSScriptRoot\compilar-launcher.cmd" $app
if ($LASTEXITCODE -ne 0) { throw 'O launcher nao compilou.' }

Copy-Item "$port\build\shadps4.exe" $motor -Force
$crt = Get-ChildItem 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Redist\MSVC\*\x64\Microsoft.VC143.CRT' -Directory | Sort-Object FullName | Select-Object -Last 1
if (-not $crt) { throw 'Runtime do Visual C++ nao encontrado.' }
Copy-Item "$($crt.FullName)\*.dll" $motor -Force

Copy-Item "$port\engine\LICENSE" "$app\licencas\shadPS4-GPL-2.0.txt" -Force
Copy-Item "$port\engine\LICENSES\*.txt" "$app\licencas" -Force
New-Item -ItemType Directory -Force "$app\licencas\patches" | Out-Null
Copy-Item "$port\patches\*.patch" "$app\licencas\patches" -Force
$aviso = @"
O motor em motor\shadps4.exe e o shadPS4 v0.22.5 (https://github.com/shadps4-emu/shadPS4),
licenca GPL-2.0-or-later, com as mudancas da pasta patches. O codigo-fonte completo correspondente
esta em motor-fonte.zip, na mesma pagina de onde este pacote foi baixado. Ao redistribuir, inclua-o.
O launcher tambem e GPL-2.0-or-later. Star Ocean e marca da Square Enix; este projeto nao tem ligacao
com ela e nao inclui arquivos do jogo.
"@
[IO.File]::WriteAllText("$app\licencas\LEIA-ME.txt", $aviso, (New-Object Text.UTF8Encoding $false))
if (-not (Test-Path "$app\launcher.json")) { [IO.File]::WriteAllText("$app\launcher.json", "{`n  `"versao_do_motor`": `"$versao`",`n  `"repositorio`": `"$projeto`"`n}`n", (New-Object Text.UTF8Encoding $false)) }

$tmp = Join-Path $env:TEMP ("so5-motor-" + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory $tmp | Out-Null
try {
  Copy-Item "$motor\*.exe", "$motor\*.dll" $tmp; Copy-Item "$app\licencas" $tmp -Recurse
  $zip = "$dist\motor-win64.zip"; if (Test-Path $zip) { Remove-Item $zip }
  Compress-Archive "$tmp\*" $zip
} finally { Remove-Item $tmp -Recurse -Force }
"SHA-256 motor-win64.zip: " + (Get-FileHash $zip -Algorithm SHA256).Hash.ToLower()
Get-ChildItem $app -Recurse -File | Where-Object FullName -NotLike '*\user\*' | Measure-Object Length -Sum | ForEach-Object { "{0} arquivos, {1:N1} MB" -f $_.Count, ($_.Sum / 1MB) }
