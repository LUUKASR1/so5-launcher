# Launcher para Star Ocean 5 no Windows

Launcher em português para rodar **Star Ocean: Integrity and Faithlessness** (PS4) no Windows, com
uma versão do [shadPS4](https://github.com/shadps4-emu/shadPS4) ajustada para este jogo.

![Tela inicial do launcher](docs/inicio.png)

> **Este projeto não inclui o jogo, chaves nem arquivos da Sony ou da Square Enix.** Você precisa de
> uma cópia extraída do seu próprio PS4. Não peça nem compartilhe cópias aqui.

## O que funciona

| Recurso | Situação |
|---|---|
| Launcher: configurações, saves, troféus, cache, DLC e relatórios | Pronto, testado com arquivos de exemplo |
| Correção do travamento ao iniciar (textura BC6H) | Incluída no motor |
| Jogo do início ao fim, gráficos e 60 FPS | **Ainda não validado pelo projeto** |
| FSR 1 com nitidez, HDR e V-Sync | Opções do motor, expostas no launcher |
| DLSS | Não há |

## Requisitos

- Windows 11 de 64 bits
- Processador com AVX2
- Placa de vídeo com Vulkan e driver atualizado
- O jogo extraído do seu PS4 (CUSA03219 ou CUSA03246), com `eboot.bin` e `sce_sys` na mesma pasta

## Como usar

1. Baixe `Star-Ocean-5-Launcher-win64.zip` na página de *Releases* e extraia em uma pasta comum,
   fora de `Arquivos de Programas`.
2. Abra `Star Ocean 5.exe` e escolha a pasta do jogo.
3. Clique em **Jogar**. Durante o jogo, F3 abre as opções do motor.

O Windows pode avisar que o programa é desconhecido, porque ele não tem assinatura digital. Confira o
SHA-256 do arquivo com o que aparece na página da versão.

### Saves, troféus e DLC

- **Saves:** o launcher faz backup antes de cada partida e importa saves já descriptografados. Save
  criptografado do PS4 é recusado, porque a chave fica no console.
- **Troféus:** precisam da chave de troféus do seu próprio console.
- **DLC:** cada DLC extraída fica em sua pasta, dentro de uma pasta `CUSA03219`. PKG não é lido.

![Tela de configurações](docs/configuracoes.png)

## Relatar um problema

No launcher, use **Manutenção > Relatar no GitHub**. Ele cria um ZIP com os logs e abre a página
preenchida. O ZIP não leva chaves nem contas e tira seu nome de usuário e e-mails, mas mostra o
caminho das suas pastas: abra e confira antes de anexar. As issues são públicas.

## Compilar

Você precisa do Git e do Visual Studio Build Tools 2022 com C++, CMake e clang.

```bat
obter-motor.cmd
compilar.cmd
powershell -ExecutionPolicy Bypass -File launcher\empacotar.ps1
```

O resultado fica em `dist`. Para testar só a lógica do launcher, rode `launcher\testar.cmd`.

| Pasta | Conteúdo |
|---|---|
| `launcher` | Launcher em C# e WPF, com os testes |
| `patches` | Mudanças feitas no shadPS4 v0.22.5 |
| `docs` | Imagens desta página |

## Licença e créditos

- Launcher e scripts: GPL-2.0-or-later, veja [LICENSE](LICENSE).
- Motor: shadPS4, GPL-2.0-or-later, dos autores do shadPS4. O código completo usado em cada versão
  vai junto na página da versão, em `motor-fonte.zip`.
- A correção BC6H é uma adaptação do patch de Itsyuka, publicado na
  [lista de compatibilidade do shadPS4](https://github.com/shadps4-compatibility/shadps4-game-compatibility/issues/510).

Star Ocean é marca da Square Enix e PS4 é marca da Sony. Este é um projeto de fãs, sem ligação com
essas empresas nem com a equipe do shadPS4. Não leve ao shadPS4 problemas desta versão modificada.
