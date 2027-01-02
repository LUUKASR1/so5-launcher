# Desenha os botoes do Xbox no estilo dos do Star Ocean 5 (nada aqui vem dos arquivos do jogo) e
# grava botoes.png e botoes.inc, que o motor embute (gpu/shim/bbport_so5_buttons.cpp).
# O controle grande e a linha do titulo estao em controle.py.
# Uso: python botoes.py   (Windows: usa a fonte Bahnschrift do sistema, so para desenhar)
import os, numpy as np
from PIL import Image, ImageDraw, ImageFont
Z = 8                                   # desenha oito vezes maior e reduz
AQUI = os.path.dirname(os.path.abspath(__file__))
CORES = {'A': (104, 214, 70), 'B': (255, 92, 84), 'X': (84, 160, 255), 'Y': (255, 205, 56)}
def eixos(w, h):
    y, x = np.mgrid[0:h * Z, 0:w * Z]; return (x + .5) / Z, (y + .5) / Z
def curva(r, ponto, *cols):
    return [np.interp(r, ponto, c) for c in cols]
def por_lado(uy, cima, lado, baixo):   # uy: 1 em cima, 0 dos lados, -1 em baixo
    return lado + (cima - baixo) / 2 * uy + ((cima + baixo) / 2 - lado) * uy * uy
def disco(fundo):
    x, y = eixos(60, 60); dx, dy = x - 30, 30 - y; r = np.hypot(dx, dy); uy = dy / np.maximum(r, 1e-6)
    if fundo:
        v = por_lado(uy, *curva(r, [0, 5, 10, 16, 19, 21, 22.5, 23.5, 24.5], [68, 73, 81, 91, 80, 67, 60, 35, 5], [68, 71, 79, 91, 84, 70, 48, 18, 5], [68, 71, 79, 91, 84, 68, 32, 8, 5]))
        a = np.interp(r, [27.2, 28.9], [1, 0])
    else:
        v = por_lado(uy, *curva(r, [0, 5, 10, 16, 19, 21.5, 23.5, 25.7, 26.5, 27.1], [68, 74, 92, 119, 130, 142, 167, 212, 120, 0], [68, 71, 79, 92, 95, 97, 102, 136, 90, 0], [68, 70, 72, 68, 58, 54, 46, 33, 18, 0]))
        a = np.interp(r, [27.2, 29.6], [1, 0])
    return np.dstack([v, v, v, a * 255])
def chapa(w, h, meia, y0, y1, face):
    """peca de contorno meia(y) (meia largura em volta do centro), com borda preta e chanfro"""
    from scipy.ndimage import distance_transform_edt as dist, gaussian_filter as suave
    x, y = eixos(w, h); dentro = (np.abs(x - w / 2) < np.interp(y, *meia, left=0, right=0)) & (y > y0) & (y < y1)
    d = dist(dentro) / Z; gy, gx = np.gradient(suave(d, Z)); n = np.maximum(np.hypot(gx, gy), 1e-6); uy = np.clip(gy / n, -1, 1)
    b = por_lado(uy, *curva(d, [1.0, 1.8, 2.6, 3.6, 4.6], [0, 180, 185, 140, 95], [0, 120, 128, 104, 90], [0, 30, 40, 50, 62]))
    f = np.interp(y, *face); m = np.interp(d, [3.6, 5.2], [0, 1]); v = b * (1 - m) + f * m
    fora = dist(~dentro) / Z; a = np.where(dentro, 1, np.interp(fora, [0, 1.3], [.6, 0]))
    return np.dstack([np.where(dentro, v, 0)] * 3 + [a * 255])
def texto(im, s, alto, cor, cy, peso='Bold', grad=.16):
    """letras com altura de maiuscula `alto`, centradas em cy, com um fio escuro em volta"""
    h, w = im.shape[:2]; f = ImageFont.truetype('bahnschrift.ttf', int(alto * Z / .72)); f.set_variation_by_name(peso)
    bx = f.getbbox(s); m = Image.new('L', (w, h)); d = ImageDraw.Draw(m)
    px, py = w / 2 - (bx[0] + bx[2]) / 2, cy * Z - (bx[1] + bx[3]) / 2
    o = Image.new('L', (w, h)); ImageDraw.Draw(o).text((px, py), s, 255, f, stroke_width=int(Z * 1.1)); d.text((px, py), s, 255, f)
    return pinta(im, np.array(m) / 255., np.array(o) / 255., cor, cy, alto, grad)
def pinta(im, m, o, cor, cy, alto, grad=.16):
    y = (np.arange(im.shape[0]) + .5) / Z; k = np.interp(y, [cy - alto / 2, cy + alto / 2], [1 + grad, 1 - grad])[:, None, None]
    im = im.copy(); im[:, :, :3] = im[:, :, :3] * (1 - .55 * o[:, :, None]); m = m[:, :, None]
    im[:, :, :3] = im[:, :, :3] * (1 - m) + np.clip(np.array(cor)[None, None] * k, 0, 255) * m
    return im
def reduz(im, w, h):
    p = im.copy(); p[:, :, :3] *= p[:, :, 3:] / 255                 # multiplicado pela transparencia, para a borda nao clarear
    p = np.dstack([np.array(Image.fromarray(p[:, :, c].astype(np.float32), 'F').resize((w, h), Image.BOX if im.shape[0] == h * Z else Image.LANCZOS)) for c in range(4)])
    a = np.clip(p[:, :, 3:], 0, 255); c = np.where(a > .5, p[:, :, :3] * 255 / np.maximum(a, 1e-3), 0)
    return Image.fromarray(np.rint(np.dstack([np.clip(c, 0, 255), a])).astype(np.uint8), 'RGBA')
BRANCO = (244, 244, 244)
P = {}
for l, c in CORES.items():
    for nome, fundo in (('', False), ('_f', True)): P[l + nome] = texto(disco(fundo), l, 30.5 if not fundo else 28.5, c, 30)
omb = ([10.9, 30, 34, 38, 42, 46, 48, 49.6], [28, 27.6, 26.2, 23.6, 20, 14.5, 9, 0]); gat = ([6, 7, 8, 10, 12.5, 15, 20, 30, 40, 50, 54.4], [3, 6.5, 8.6, 11.2, 14, 15.8, 17.9, 20, 22.9, 26, 27])
for l in 'LR':
    P[l + 'B'] = texto(chapa(60, 60, omb, 10.9, 49.6, ([28, 39, 44], [95, 72, 64])), l + 'B', 17, BRANCO, 27.5, 'SemiBold', .03)
    P[l + 'T'] = texto(chapa(60, 60, gat, 6, 54.4, ([28, 41, 48], [95, 70, 62])), l + 'T', 17, BRANCO, 36.5, 'SemiBold', .03)
def cantos(y0, y1, w, r):
    y = np.linspace(y0, y1, 80); k = np.minimum(y - y0, y1 - y); return (list(y), list(w - r + np.sqrt(np.maximum(r * r - np.maximum(r - k, 0) ** 2, 0))))
def pilula(w, h, y0, y1, meia, s, alto): return texto(chapa(w, h, cantos(y0, y1, meia, 5), y0, y1, ([y0, y1], [98, 62])), s, alto, BRANCO, (y0 + y1) / 2, 'SemiBold', .03)
P['BACK'] = pilula(60, 60, 14, 46, 29, 'BACK', 13.5)
v = disco(False); m = Image.new('L', (480, 480)); d = ImageDraw.Draw(m)   # "Exibir": duas janelas
d.rectangle([19 * Z, 20 * Z, 33 * Z, 32 * Z], 255); d.rectangle([21.6 * Z, 22.6 * Z, 30.4 * Z, 29.4 * Z], 0); d.rectangle([24.6 * Z, 25.6 * Z, 43.4 * Z, 41.4 * Z], 0); d.rectangle([26 * Z, 27 * Z, 41 * Z, 40 * Z], 255); d.rectangle([28.6 * Z, 29.6 * Z, 38.4 * Z, 37.4 * Z], 0)
m = np.array(m) / 255.; P['VIEW'] = pinta(v, m, m * 0, BRANCO, 30, 24, .03)
P['START'] = pilula(118, 40, 1, 39, 58, 'START', 17); P['MENU'] = pilula(118, 40, 1, 39, 58, 'MENU', 17)
# imagem do jogo, largura, altura, assinatura, celulas: x, y, lado(s), desenho, desenho no Xbox 360
from assinaturas import LISTA
from controle import controle, titulo
PRONTO = {'PAD' + ('360' if v else '') + ('_R' if r else ''): controle(v, r) for v in (False, True) for r in (False, True)}
PRONTO |= {'T_' + s + ('_f' if f else ''): titulo('PRESSIONE O BOTÃO ' + s, f) for s in ('MENU', 'START') for f in (False, True)}
W = 1024; folha = Image.new('RGBA', (W, 2048)); x = y = alto = 0; feito = {}
def poe(nome, w, h):
    global x, y, alto
    if (nome, w, h) in feito: return feito[nome, w, h]
    i = PRONTO[nome] if nome in PRONTO else reduz(P[nome], w, h); assert i.size == (w, h)
    if x + w > W: x = 0; y += alto; alto = 0
    folha.paste(i, (x, y)); feito[nome, w, h] = (x, y); x += w; alto = max(alto, h); return feito[nome, w, h]
linhas = ['// Gerado por botoes.py: imagem do jogo (largura, altura, lugar e assinatura) e os botoes dela.\n']
for arq, w, h, pos, ass, cel in LISTA:
    linhas.append(f'{{"{arq}", {w}, {h}, {pos}, 0x{ass:016x}ull, {{'); 
    for cx, cy, cw, ch, n, *resto in cel:
        u, v = poe(n, cw, ch), poe(resto[0] if resto else n, cw, ch); partes = resto[1] if len(resto) > 1 else [(0, 0, cw, ch)]
        if partes == 'redondo':
            opaco = np.array(folha.crop((*u, u[0] + cw, u[1] + ch)))[:, :, 3] > 253; partes = []
            for i, l in enumerate(opaco):
                if l.any():
                    a, b = np.flatnonzero(l)[[0, -1]]
                    if partes and partes[-1][0] == a and partes[-1][2] == b + 1 - a: partes[-1][3] += 1
                    else: partes.append([a, i, b + 1 - a, 1])
        for x0, y0, w0, h0 in partes: linhas.append(' {%d,%d,%d,%d, {{%d,%d},{%d,%d}}},' % (cx + x0, cy + y0, w0, h0, u[0] + x0, u[1] + y0, v[0] + x0, v[1] + y0))
    linhas.append('}},\n')
folha = folha.crop((0, 0, W, y + alto)); folha.save(AQUI + '/botoes.png', optimize=True); open(AQUI + '/botoes.inc', 'w', newline='\n').write(''.join(linhas)); print(folha.size, os.path.getsize(AQUI + '/botoes.png'))
