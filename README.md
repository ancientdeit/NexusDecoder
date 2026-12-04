# NexusDecoder

NexusDecoder to niezależny menedżer modów Cyberpunk 2077 dla Windows x64. Odczytuje archiwa `.nx`, pokazuje docelowe pliki, zapisuje instalacje i umożliwia ich cofnięcie. Do działania nie potrzebuje konta Nexus Mods.

## Instalacja moda

1. Pobierz artefakt **NexusDecoder-win-x64** z udanego przebiegu [Windows x64 build](https://github.com/ancientdeit/NexusDecoder/actions/workflows/build-windows.yml).
2. Wypakuj pobrany artefakt, a następnie `NexusDecoder-win-x64.zip`. Uruchom `NexusDecoder.App.exe`. W pakiecie jest środowisko .NET 10 dla Windows x64.
3. Wybierz główny katalog Cyberpunk 2077. Aplikacja szuka w nim `bin/x64/Cyberpunk2077.exe`.
4. Wybierz **Otwórz archiwum…**. Sprawdź ścieżki i ewentualne kolizje w podglądzie, a potem wybierz **Zainstaluj mod…**. Zamknij grę i inne menedżery modów na czas instalacji lub usuwania.
5. W zakładce **Zainstalowane mody** wybierz mod i kliknij **Usuń zaznaczony mod…**. Jeżeli instalacja zastąpiła plik, aplikacja przywróci jego kopię. Jeżeli treść zmieniła się od instalacji, aplikacja przerwie usuwanie i wskaże kolizję.

**Eksportuj pliki…** wypakowuje archiwum do nowego podfolderu w wybranym miejscu. Eksport zawiera `_nexusdecoder-index.json` z listą oryginalnych nazw i nazw użytych po wypakowaniu. Przed ręcznym skopiowaniem plików do gry sprawdź ich ścieżki. Ręczne kopiowanie nie tworzy wpisu w rejestrze instalacji.

## Archiwum zawiera tylko hashe

Nexus Mods App potrafi zapisać treść plików pod nazwami złożonymi z 16 cyfr szesnastkowych. Takie archiwum nie zawiera informacji, gdzie w grze był dany plik. Wybierz **Wczytaj mapowanie…** albo wpisz prawidłową ścieżkę w kolumnie **Ścieżka w grze**. Przykład to `archive/pc/mod/nazwa.archive`. Podejrzane, niejednoznaczne i niezgodne wpisy wymagają weryfikacji. Jeśli jeden mod korzysta z kilku archiwów, sprawdź jego kompletną listę plików i powtórz instalację dla potrzebnych paczek.

Dla **Cyber Engine Tweaks** dostępne jest [gotowe mapowanie](maps/cyber-engine-tweaks.json) na podstawie oficjalnych paczek CET od 1.34.1 do 1.38.1 (osiem wydań). Wczytaj JSON i sprawdź liczbę dopasowań. Archiwum zawierające pełną paczkę z tych wydań powinno dopasować 19 plików. [Oficjalne wydania CET](https://github.com/maximegmd/CyberEngineTweaks/releases)

Jeżeli nadal masz działające CLI Nexus Mods App i jego bazę danych, otwórz PowerShell w katalogu aplikacji po jej zamknięciu i zapisz listę plików wybranej grupy moda. Nazwę loadoutu i grupy zastąp własnymi.

```powershell
.\NexusMods.App.exe as-main loadout group list --loadout "Mój loadout" --group "Mój mod" | Out-File -Encoding utf8 .\mapa.txt
```

Możesz też utworzyć plik JSON i podać hash oraz znaną ścieżkę dla każdego potrzebnego pliku. Pole `size` pozwala dodatkowo sprawdzić rozmiar, a `index` wskazać konkretny wpis widoczny w podglądzie.

```json
{
  "entries": [
    {
      "hash": "0123456789ABCDEF",
      "path": "archive/pc/mod/nazwa.archive"
    }
  ]
}
```

Jeżeli dane zawierają tylko treść, wyeksportuj pliki i poszukaj ścieżek w oryginalnej paczce moda lub na jego stronie. Opcja **Pomiń wpisy bez ścieżki** zezwala na instalację tylko części paczki. Ma sens na przykład wtedy, gdy pozostałe wpisy są plikami dokumentacji.

## Kopie i ograniczenia

- Rejestr instalacji, dziennik przerwanej operacji i nadpisane pliki są przechowywane w `%LOCALAPPDATA%\NexusDecoder\games`. Zachowaj ten katalog do czasu usunięcia modów.
- Podgląd blokuje konflikty między zarejestrowanymi modami. Aby zamienić jeden mod na inny, usuń najpierw aktualnego właściciela ścieżki. Zastąpienie pliku spoza rejestru wymaga potwierdzenia jego ścieżki.
- Instalacja obsługuje popularne katalogi modów Cyberpunka, w tym `archive/pc/mod`, `mods`, `r6/scripts`, `r6/tweaks`, `r6/config`, `red4ext`, `bin/x64/plugins` i `engine/config`, oraz wybrane biblioteki ładujące z `bin/x64`. Obsługiwany jest pełny układ plików Cyber Engine Tweaks. Pliki bazowe `archive/pc/content` i `archive/pc/ep1`, plik wykonywalny gry i zapisy są poza zakresem.
- Aplikacja zapisuje pliki na dysku. Wymagania modów, kolejność ładowania oraz dodatkowe kroki, takie jak kompilacja REDmod, pozostają zgodne z instrukcjami autorów modów.

## Budowanie

Kod modułu odczytu i instalacji można testować na macOS z SDK .NET `10.0.404` z `global.json`.

```sh
dotnet test tests/NexusDecoder.Core.Tests/NexusDecoder.Core.Tests.csproj -c Release
```

[Windows x64 build](.github/workflows/build-windows.yml) buduje samodzielny pakiet WinForms na natywnym runnerze, sprawdza jego start i generuje `SHA256SUMS.txt`. Wypchnięcie tagu w formacie `v0.1.0` uruchamia również publikację GitHub Release. Pakiety są niepodpisane.

Projekt i używana biblioteka [NexusMods.Archives.Nx](https://github.com/Nexus-Mods/NexusMods.Archives.Nx) są udostępniane na licencji [GPL-3.0](LICENSE.md). NexusDecoder jest niezależnym projektem.
