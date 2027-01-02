# Desenhos grandes dos botoes do Xbox, feitos do zero: o controle da tela de Configuracoes e a linha
# "PRESSIONE O BOTAO ..." do titulo. Usado por botoes.py; devolve imagens prontas, no tamanho do jogo.
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy.interpolate import PchipInterpolator, splev, splprep
from scipy.ndimage import distance_transform_edt as dist, gaussian_filter as suave
Z = 8; W, H = 496, 278                       # a caixa do controle; o canto dela e (612, 14) na imagem
CORPO = (29, 22, 22); PECA = (72, 68, 66); CLARO = (98, 93, 91); FIO = (112, 107, 105); LINHA = (50, 252, 255); BRILHO = (1, 110, 222)
CORES = {'A': (104, 214, 70), 'B': (255, 92, 84), 'X': (84, 160, 255), 'Y': (255, 205, 56)}
CX = 248                                     # o meio do controle na caixa
# metade direita do contorno, do meio em cima ao meio em baixo: distancia do meio, altura
CONTORNO = [(0, 22), (8, 22), (40, 22), (72, 21), (84, 17), (110, 15), (146, 21), (170, 38), (186, 72), (199, 120), (208, 172), (211, 215), (206, 248), (192, 268), (172, 273), (154, 263), (140, 243), (126, 218), (112, 200), (92, 191), (60, 188), (30, 185), (8, 184), (0, 184)]
def curva(pontos, fechada=False):
    p = np.array(pontos, float); t, _ = splprep(p.T, s=0, per=fechada, k=3); return list(zip(*splev(np.linspace(0, 1, 900), t)))
def controle(velho, com_r):
    """velho: BACK e START do Xbox 360 (senao VIEW e MENU); com_r: a linha do analogico direito"""
    im = Image.new('RGB', (W * Z, H * Z), CORPO); d = ImageDraw.Draw(im); m = Image.new('L', im.size); dm = ImageDraw.Draw(m)
    S = lambda *p: [(x * Z, y * Z) for x, y in p]
    meia = curva(CONTORNO); dm.polygon(S(*[(CX + x, y) for x, y in meia], *[(CX - x, y) for x, y in reversed(meia)]), 255)
    def roda(x, y, r, cheio=None, fio=None, g=1.2):
        d.ellipse([(x - r) * Z, (y - r) * Z, (x + r) * Z, (y + r) * Z], cheio, fio, int(g * Z))
    def linha(*p, cor=FIO, g=1.2): d.line(S(*p), cor, int(g * Z), joint='curve')
    def letras(x, y, s, alto, cor, peso='SemiBold'):
        f = ImageFont.truetype('bahnschrift.ttf', int(alto * Z / .72)); f.set_variation_by_name(peso); b = f.getbbox(s); d.text((x * Z - (b[0] + b[2]) / 2, y * Z - (b[1] + b[3]) / 2), s, cor, f)
    for l in (-1, 1):
        X = lambda v: CX + l * v
        bot = [(76, 12), (88, 8.5), (112, 7), (138, 11), (156, 21), (163, 31), (150, 24), (128, 18), (106, 16.5), (80, 22)]   # LB e RB
        dm.polygon(S(*[(X(x), y) for x, y in curva(bot + bot[:1], True)]), 255); d.polygon(S(*[(X(x), y) for x, y in curva(bot + bot[:1], True)]), PECA)
        linha(*[(X(x), y) for x, y in curva([(80, 22), (106, 17), (128, 18.5), (150, 24.5), (164, 32)])])
        linha(*[(X(x), y) for x, y in curva([(211, 196), (196, 222), (170, 232), (143, 228), (130, 221)])], cor=(74, 69, 68))  # o punho
    def analogico(x, y):
        roda(x, y, 34, None, FIO); roda(x, y, 24, PECA, CLARO); roda(x, y, 17, (64, 60, 58), (38, 33, 32), 1.6)
    analogico(CX - 128, 88); analogico(CX + 66, 143)
    roda(CX - 66, 143, 34, None, FIO)                                       # o direcional
    if velho: roda(CX - 66, 143, 27, (46, 41, 40), (84, 79, 77))
    b, c = 8.4, 24.5; x, y = CX - 66, 143
    d.polygon(S((x - b, y - c), (x + b, y - c), (x + b, y - b), (x + c, y - b), (x + c, y + b), (x + b, y + b), (x + b, y + c), (x - b, y + c), (x - b, y + b), (x - c, y + b), (x - c, y - b), (x - b, y - b)), PECA)
    for u, v in ((0, -1), (0, 1), (-1, 0), (1, 0)):
        d.polygon(S((x + u * 20.5, y + v * 20.5), (x + u * 15 + v * 3.6, y + v * 15 + u * 3.6), (x + u * 15 - v * 3.6, y + v * 15 - u * 3.6)), (150, 145, 143))
    roda(CX + 128, 88, 46, None, FIO)                                       # A, B, X e Y
    for s, u, v in (('Y', 0, -1), ('A', 0, 1), ('X', -1, 0), ('B', 1, 0)):
        roda(CX + 128 + u * 28.5, 88 + v * 28.5, 13, PECA); letras(CX + 128 + u * 28.5, 88 + v * 28.5, s, 13.5, CORES[s], 'Bold')
    roda(CX, 58, 17, (46, 41, 40), FIO); roda(CX, 58, 11.5, PECA, CLARO)     # o botao do meio, liso
    for l, s in ((-1, 'BACK' if velho else 'VIEW'), (1, 'START' if velho else 'MENU')):
        x = CX + l * 42; letras(x, 78, s, 5.6, (238, 236, 235), 'Regular'); d.rounded_rectangle([(x - 9) * Z, 86 * Z, (x + 9) * Z, 96 * Z], 5 * Z, PECA)
    a = np.array(m) > 127; fora = dist(~a) / Z; alfa = np.where(a, 255, np.interp(fora, [0, .5, 1.5, 2.5, 3.5, 4.5, 6], [190, 165, 130, 92, 60, 32, 0]))
    cor = np.where(a[:, :, None], np.array(im), np.array(BRILHO)[None, None]).astype(float)
    # as linhas: as pontas de fora ficam onde estao as do jogo
    l = Image.new('L', im.size); d = ImageDraw.Draw(l); R = lambda x0, y0, x1, y1: d.rectangle([x0 * Z, y0 * Z, x1 * Z - 1, y1 * Z - 1], 255)
    R(6, 17, 98, 19); R(398, 17, 490, 19); R(CX + 171, 87, 490, 89)
    p, q = np.array((6., 88.)), np.array((CX - 92., 139.)); d.line(S(p, q), 255, 2 * Z)               # direcional
    u, v = np.array((6., 200.)), np.array((CX - 128 - 15., 104.))                                      # analogico
    k = np.linalg.solve(np.array([q - p, u - v]).T, u - p)[0]; z = p + (q - p) * k; n = (v - u) / np.linalg.norm(v - u)
    d.line(S(z - n * 60, z + n * 60), 0, 8 * Z); d.line(S(p, z - (q - p) / np.linalg.norm(q - p) * 6), 255, 2 * Z); d.line(S(z + (q - p) / np.linalg.norm(q - p) * 6, q), 255, 2 * Z)
    d.line(S(u, v), 255, 2 * Z)
    if com_r: R(310.5, 166, 312.5, 216)
    d.rectangle([0, 0, 6 * Z - 1, H * Z], 0); l = np.array(l) > 127
    cor[l] = LINHA; alfa = np.where(l, 255, alfa)
    r = np.dstack([cor * alfa[:, :, None] / 255, alfa]).reshape(H, Z, W, Z, 4).mean((1, 3)); t = r[:, :, 3:]
    return Image.fromarray(np.rint(np.dstack([np.where(t > .5, r[:, :, :3] * 255 / np.maximum(t, 1e-3), 0).clip(0, 255), t])).astype(np.uint8), 'RGBA')
FONTE = ('cambria.ttc', .88)
def titulo(s, aceso, w=544, h=66, base=48, alto=27, fonte=FONTE):
    """branco com brilho azul, centrado como a linha do jogo; `aceso` e a linha escolhida"""
    f = ImageFont.truetype(fonte[0], 400); b = f.getbbox('E'); f = ImageFont.truetype(fonte[0], int(400 * alto * Z / (b[3] - b[1])))
    b = f.getbbox(s); m = Image.new('L', (b[2] + 80, 120 * Z)); ImageDraw.Draw(m).text((40, 80 * Z), s, 255, f, anchor='ls'); larg = int(m.width * fonte[1]); m = m.resize((larg, m.height), Image.LANCZOS)
    c = m.getbbox(); t = Image.new('L', (w * Z, h * Z)); t.paste(m, (int(271 * Z - (c[0] + c[2]) / 2), (base - 80) * Z)); M = np.array(t, float).reshape(h, Z, w, Z).mean((1, 3)) / 255
    g = 1 - np.exp(-3.5 * suave(M, 5.77)); g = np.where(g < .012, 0, g)
    cor = np.dstack([np.interp(g * 255, [0, 20, 50, 80, 110, 140, 170], c) for c in ((78, 81, 85, 89, 93, 96, 97), (170, 180, 197, 211, 224, 235, 241), (184, 194, 210, 222, 235, 244, 250))]) if aceso else np.full((h, w, 3), (77., 163., 177.))
    a = M + (1 - M) * g; x = np.where(a[:, :, None] > .002, (255 * M[:, :, None] + cor * ((1 - M) * g)[:, :, None]) / np.maximum(a, 1e-3)[:, :, None], 0)
    return Image.fromarray(np.rint(np.dstack([x.clip(0, 255), a * 255])).astype(np.uint8), 'RGBA')
