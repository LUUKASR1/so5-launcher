# Onde cada imagem do jogo e reconhecida (1 KB dela, FNV-1a) e onde ficam os botoes.
# Celula: x, y, largura, altura, desenho, desenho no Xbox 360 e, se nao for inteira, os pedacos dela
# ('redondo': so onde o desenho e opaco, para o que esta em volta continuar o do jogo).
CONTROLES = []                            # a tela de Configuracoes: dois do menu e dois da batalha
for dx, dy, r in ((0, 0, ''), (0, 321, ''), (0, 642, '_R'), (1721, 0, '_R')):
    CONTROLES += [(561 + dx, 16 + dy, 43, 43, 'LB'), (1117 + dx, 16 + dy, 43, 43, 'RB')]
    CONTROLES += [(1122 + dx, 96 + 36 * i + dy, 31, 31, b) for i, b in enumerate('BAYX')]
    # na batalha o icone "R" e a palavra "Camera" ficam entre os punhos
    CONTROLES.append((612 + dx, 14 + dy, 496, 278, 'PAD' + r, 'PAD360' + r, [(0, 0, 496, 216), (0, 216, 200, 62), (350, 216, 146, 44), (363, 260, 133, 18)] if r else [(0, 0, 496, 278)]))
LISTA = [
    ("Icons", 1024, 512, 694272, 0x264f2fbd2496c5e1, [(742, 0, 60, 60, 'A'), (0, 146, 60, 60, 'A_f'), (61, 146, 60, 60, 'LB'), (122, 146, 60, 60, 'LT'), (183, 146, 60, 60, 'B'), (244, 146, 60, 60, 'B_f'), (305, 146, 60, 60, 'RB'), (560, 137, 60, 60, 'RT'), (603, 73, 60, 60, 'Y'), (620, 0, 60, 60, 'Y_f'), (664, 73, 60, 60, 'X'), (682, 137, 60, 60, 'X_f'), (681, 0, 60, 60, 'VIEW', 'BACK')]),
    ("KeyGuide", 1024, 64, 90368, 0xddca51cc95d5e7c1, [(771, 3, 39, 39, 'B')]),
    ("Emotion", 512, 512, 596480, 0xe19a7be107a95ea0, [(203, 271, 40, 40, 'B_f'), (249, 271, 41, 41, 'B'), (296, 271, 41, 41, 'A'), (344, 271, 40, 40, 'A_f')]),
    ("PrivateAction", 1024, 512, 476672, 0xa6fed329af7a1eb2, [(554, 100, 40, 40, 'B_f'), (608, 109, 41, 41, 'B'), (553, 147, 41, 41, 'A'), (609, 156, 40, 40, 'A_f')]),
    ("PracticeKat", 1024, 512, 888320, 0x0fd1b403820b56bf, [(106, 198, 43, 43, 'B')]),
    ("Pause", 2048, 128, 241664, 0x7112974ea4da4aa2, [(1396, 10, 118, 40, 'MENU', 'START')]),
    ("FM_Setting", 4096, 1024, 1739776, 0x1761dc5aee64f228, CONTROLES),
    ("Title", 2048, 2048, 9903104, 0xe8d1453e9ba08c3a, [(4, 1181, 544, 66, 'T_MENU', 'T_START'), (4, 1254, 544, 66, 'T_MENU_f', 'T_START_f')]),
    ("Img_Tutorial_580", 1024, 512, 563200, 0xac028d1b3398a6f1, [(190, y, 35, 35, b, b, 'redondo') for y, b in ((129, 'A'), (209, 'B'), (313, 'A'), (394, 'B'))]),
]
