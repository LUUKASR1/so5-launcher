# Monta port\publicar: "repositorio" (arquivos da pagina) e "release" (pacotes da versao).
# So trabalha no PC: nao faz commit, nao envia nada. Os pacotes saem de uma pasta temporaria limpa,
# nunca de dist, que pode ter saves, logs e o caminho do jogo.
$ErrorActionPreference = 'Stop'
$port = $PSScriptRoot; $versao = '0.22.5-so5.1'
$pub = Join-Path $port 'publicar'; $repo = "$pub\repositorio"; $rel = "$pub\release"
# Esvazia as duas pastas, mas preserva o historico do Git.
foreach ($d in $repo, $rel) { New-Item -ItemType Directory -Force $d | Out-Null; Get-ChildItem $d -Force | Where-Object Name -ne '.git' | Remove-Item -Recurse -Force }

# Lista fechada: o que nao esta aqui nao e publicado.
foreach ($f in 'README.md', 'LICENSE', '.gitignore', '.gitattributes', 'obter-motor.cmd', 'compilar.cmd', 'preparar-github.ps1') { Copy-Item "$port\$f" $repo }
foreach ($d in '.github', 'docs', 'patches', 'launcher') { Copy-Item "$port\$d" $repo -Recurse }

$tmp = Join-Path $env:TEMP ('so5-release-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory $tmp | Out-Null
try {
  # Codigo-fonte completo do motor, com os patches ja aplicados e as dependencias.
  cmd /c "git -c core.quotepath=off -C `"$port\engine`" ls-files --recurse-submodules > `"$tmp\lista.txt`""
  if ($LASTEXITCODE -ne 0) { throw 'Nao foi possivel listar o codigo do motor.' }
  # ZipArchive, e nao tar.exe: algumas dependencias tem nomes em japones, russo e emoji.
  Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
  $lista = [IO.File]::ReadAllLines("$tmp\lista.txt", [Text.Encoding]::UTF8)
  $zip = [IO.Compression.ZipFile]::Open("$rel\motor-fonte.zip", 'Create', [Text.Encoding]::UTF8)
  try { foreach ($n in $lista) { [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$port\engine\$($n.Replace('/', '\'))", $n, 'Optimal') } } finally { $zip.Dispose() }

  & "$port\launcher\empacotar.ps1" -Dist $tmp | Out-Null
  if (Test-Path "$tmp\Star Ocean 5\motor\user") { throw 'O pacote tem dados de jogador.' }
  Compress-Archive "$tmp\Star Ocean 5" "$rel\Star-Ocean-5-Launcher-win64.zip"
  Copy-Item "$tmp\motor-win64.zip" $rel
} finally { Remove-Item $tmp -Recurse -Force }

$soma = Get-ChildItem $rel -Filter *.zip | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }
[IO.File]::WriteAllText("$rel\SHA256SUMS.txt", ($soma -join "`n") + "`n")
"Versao $versao"; $soma
Get-ChildItem $rel | ForEach-Object { '{0,9:N1} MB  {1}' -f ($_.Length / 1MB), $_.Name }
