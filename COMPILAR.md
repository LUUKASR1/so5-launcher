# Compilar / Building

O código-fonte completo do motor está neste repositório, em `nativo/motor/` (e também em `so5-nativo-fonte.zip`, na página da versão), junto com o launcher e os scripts.
*The complete source code of the engine is in this repository under `nativo/motor/` (and also in `so5-nativo-fonte.zip` on the release page), together with the launcher and scripts.*

Extraia numa pasta de nome curto, como `C:\so5`: alguns arquivos têm nomes longos, e o Windows recusa caminhos acima de 260 letras.
*Extract to a short folder, such as `C:\so5`: some file names are long, and Windows refuses paths over 260 characters.*

## Motor / Engine

1. Instale o [MSYS2](https://www.msys2.org) em `nativo\ferramentas\msys64`.
2. No terminal **CLANG64** do MSYS2:

   ```sh
   pacman -S --needed git python mingw-w64-clang-x86_64-{clang,lld,cmake,ninja,pkgconf,python,ffmpeg,sdl3,glslang,vulkan-headers,vulkan-loader,vulkan-memory-allocator,boost,fmt,nlohmann-json,openssl,robin-map,xxhash,zydis,zlib}
   ```

   Se faltar algum pacote, o CMake diz o nome. / If a package is missing, CMake names it.
3. Na pasta `nativo`: `bash ferramentas/m.sh "bash compilar.sh"`. O programa sai em `nativo/motor/out/win/bb-probe.exe`.

## Launcher

Precisa do Visual Studio Build Tools 2022 (C#) e do .NET Framework 4.8.

- `port\launcher-nativo\compilar.cmd C:\saida` compila para a pasta indicada; `testar.cmd` roda as verificações.
- `bash port/launcher-nativo/empacotar.sh` monta `nativo/programa`; com `zip` no fim, monta o pacote.

## Bibliotecas / Libraries

As DLLs do pacote são as do MSYS2, sem mudanças. O nome, a versão exata e a licença de cada uma estão em `programa\licencas\<pacote>\origem.txt`. O endereço do código-fonte de cada uma está no mesmo arquivo.
*The DLLs are MSYS2's, unmodified. Names, exact versions and licenses are in `origem.txt`, with the address of each source.*
