#!/bin/bash
# Monta nativo/programa (motor + bibliotecas + licencas) e nativo/Star Ocean 5.exe. Rodar depois de cada compilacao do motor.
# Saves, configuracao, traducao e cache nao sao tocados.
# Com "zip": monta so nativo/pacote/so5-nativo-win64.zip a partir do que esta instalado, sem jogo, save, traducao nem cache.
set -e; A="$(cd "$(dirname "$0")" && pwd)"; N="$(cd "$A/../../nativo" && pwd)"; B="$N/ferramentas/msys64/clang64/bin"; X="$N/motor/out/win/bb-probe.exe"
if [ "$1" = zip ]; then
  Z="$N/pacote"; rm -rf "$Z/monta"; mkdir -p "$Z/monta"; cp -r "$N/programa" "$Z/monta/"; cp "$N/Star Ocean 5.exe" "$Z/monta/"
  # Sem os dados de depuracao: 23 MB em vez de 232. Os enderecos de uma queda continuam valendo para o motor completo.
  "$B/llvm-strip.exe" "$Z/monta/programa/bb-probe.exe"; sed 's/\r*$/\r/' "$A/LEIA-ME.txt" > "$Z/monta/LEIA-ME.txt"; cp "$A/../../recomplauncher.json" "$Z/monta/recomplauncher.json"
  python - "$(cygpath -w "$Z/monta")" "$(cygpath -w "$Z/so5-nativo-win64.zip")" <<'PY'
import os,sys,zipfile,hashlib
d,z=sys.argv[1:]; n=0
with zipfile.ZipFile(z,'w',zipfile.ZIP_DEFLATED,compresslevel=9) as o:
    for r,_,fs in os.walk(d):
        for f in sorted(fs): p=os.path.join(r,f); o.write(p,os.path.relpath(p,d)); n+=1
b=open(z,'rb').read(); print(n,'arquivos,',len(b)>>20,'MiB, sha256',hashlib.sha256(b).hexdigest())
PY
  rm -rf "$Z/monta"; exit
fi
tasklist | grep -q bb-probe && { echo "Feche o jogo antes."; exit 1; }
T="$N/programa.novo"; rm -rf "$T"; mkdir -p "$T/licencas"; cp "$X" "$T/"
python - "$(cygpath -w "$B")" "$(cygpath -w "$X")" "$(cygpath -w "$T")" <<'PY'
import os,shutil,subprocess,sys
b,x,t=sys.argv[1:]; fila=[x]; tem={f.lower():f for f in os.listdir(b)}; ja=set()
while fila:
    for l in subprocess.run([os.path.join(b,'llvm-objdump.exe'),'-p',fila.pop()],capture_output=True,text=True,check=True).stdout.splitlines():
        n=l.split(':')[1].strip().lower() if 'DLL Name:' in l else ''
        # vulkan-1.dll e a do Windows, instalada pelo driver da placa de video
        if n in tem and n not in ja and n!='vulkan-1.dll': ja.add(n); f=os.path.join(b,tem[n]); shutil.copy2(f,t); fila.append(f)
print(len(ja),'bibliotecas')
PY
# A licenca de cada biblioteca, pelo pacote do MSYS2 que a trouxe.
python - "$(cygpath -w "$N/ferramentas/msys64")" "$(cygpath -w "$T")" <<'PY'
import glob,os,shutil,sys
m,t=sys.argv[1:]; dll={f.lower() for f in os.listdir(t) if f.lower().endswith('.dll')}; visto=set(); sem=[]; n=0
for f in glob.glob(m+'/var/lib/pacman/local/*/files'):
    l=open(f,encoding='utf8').read().split('\n'); meus={os.path.basename(x).lower() for x in l if x.startswith('clang64/bin/')}&dll
    if not meus: continue
    visto|=meus; nome=os.path.basename(os.path.dirname(f)).replace('mingw-w64-clang-x86_64-',''); lic=[x for x in l if '/share/licenses/' in x and not x.endswith('/')]
    d=os.path.join(t,'licencas',nome); os.makedirs(d,exist_ok=True)
    for x in lic: shutil.copy2(os.path.join(m,x),os.path.join(d,os.path.basename(x)))
    desc=open(os.path.join(os.path.dirname(f),'desc'),encoding='utf8').read().split('\n\n'); g=lambda k: next((b.split('\n',1)[1].replace('\n',', ') for b in desc if b.startswith('%'+k+'%')),'')
    open(os.path.join(d,'origem.txt'),'w',encoding='utf8').write('\n'.join([g('NAME')+' '+g('VERSION'),g('URL'),'Licença: '+g('LICENSE'),'Arquivos: '+', '.join(sorted(meus)),'Binário do projeto MSYS2, sem mudanças. Código-fonte: https://repo.msys2.org/mingw/sources/'+g('BASE')+'-'+g('VERSION').replace(':','~')+'.src.tar.zst'])+'\n'); n+=1
    if not lic: sem.append(nome)
g=os.path.join(t,'licencas','textos-gerais'); os.makedirs(g,exist_ok=True); L=m+'/clang64/share/licenses/'
for a,b in (('cairo/COPYING-LGPL-2.1','LGPL-2.1'),('cppdap/LICENSE','Apache-2.0'),('lcms2/LICENSE-fast_float','GPL-3.0'),('libunistring/LICENSE.LIB','LGPL-3.0'),('pango/COPYING','LGPL-2.0')): shutil.copy2(L+a,os.path.join(g,b+'.txt'))
# Textos que o MSYS2 nao traz, dos projetos oficiais (xvidcore: o do Debian); os demais usam os gerais.
P=os.path.join(os.getcwd(),'licencas')
for a in os.listdir(P):
    for d in os.listdir(os.path.join(t,'licencas')):
        if d.startswith(a[:-4]+'-'): shutil.copy2(os.path.join(P,a),os.path.join(t,'licencas',d,'LICENCA.txt'))
print(n,'pacotes com origem; sem texto de licença próprio:',sem or 'nenhum','; bibliotecas sem pacote:',sorted(dll-visto) or 'nenhuma')
PY
cp "$N/motor/LICENSE" "$T/licencas/motor-GPL-2.0.txt"; cp "$N/motor/NOTICE" "$T/licencas/motor-creditos-bbport.txt"; echo "Motor modificado a partir do bbport (GPL-2.0-or-later). Codigo-fonte completo: so5-nativo-fonte.zip, em https://github.com/LUUKASR1/so5-launcher/releases" > "$T/licencas/codigo-fonte.txt"; cp "$A/novidades.txt" "$N/motor/so5/trofeus.txt" "$T/"; sed -n '1s/^# *\([^ |]*\).*/\1/p' "$A/novidades.txt" > "$T/versao.txt"
rm -rf "$N/programa"; mv "$T" "$N/programa"
cd "$A"
D="$(mktemp -d)"; cmd //c ".\\compilar.cmd $(cygpath -w "$D")"; cp "$D/Star Ocean 5.exe" "$N/"; rm -rf "$D"
echo "versao $(cat "$N/programa/versao.txt"), $(du -sm "$N/programa" | cut -f1) MiB"
