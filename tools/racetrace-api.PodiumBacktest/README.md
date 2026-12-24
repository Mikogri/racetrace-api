# PodiumBacktest

Narzędzie badawcze porównuje sześć wariantów prognozy na historycznych danych. Nie podmienia produkcyjnego predictora, nie zapisuje wyników do bazy i nie dobiera modelu automatycznie. Protokół i zachowane wyniki opisuje [raport eksperymentu](../../docs/archive/podium-backtest-2026-09-15.md), a aktualny model — [PREDICTIONS.md](../../docs/PREDICTIONS.md).

Z katalogu głównego repozytorium API:

```powershell
dotnet run --project tools/racetrace-api.PodiumBacktest -- --api racetrace-api --output artifacts/podium-backtest --iterations 50000
```

Pierwsze uruchomienie pobiera rundy, sesje i `get_ranking_data` tylko do odczytu, z lokalną konfiguracją Supabase. `--download-only` zapisuje wejścia bez symulacji, a `--offline` odtwarza snapshot bez dostępu do sieci. Nowy snapshot wymaga nowego katalogu wyjściowego. Wynikami są `report.md`, `results.json` i `cache/*.json` w ignorowanych artefaktach; nie publikuj sekretów ani nagłówków autoryzacji.

Narzędzie wymaga historycznego targetu i próbki development/holdout; brak wymaganych danych kończy test błędem, a nie wynikiem zero. Ocena wyłącza cały target weekend, nie używa przyszłej listy finałowej i nie jest dokładnym replayem bieżącego endpointu podium.

Tryby `--incident-audit` i `--ranking-incident-comparison` służą badaniom detektora na zamrożonych wejściach; nie są częścią publicznego API. Przykład audytu i zasady interpretacji są w [ALGORITHMS.md](../../docs/ALGORITHMS.md).

## Eksperyment prognozy zwycięzcy (Potential / Risk / Win Probability)

```powershell
dotnet run --project tools/racetrace-api.PodiumBacktest -c Release -- --race-win-experiment --api racetrace-api --output artifacts/race-win-experiment --iterations 20000
# Powtórzenie na tym samym snapshotcie (bez odczytów zewnętrznych):
dotnet run --project tools/racetrace-api.PodiumBacktest -c Release -- --race-win-experiment --api racetrace-api --output artifacts/race-win-experiment --iterations 20000 --offline
```

Wszystkie ukończone finały WC i WCH 2021–2026 w EM/EW, dwa momenty prognozy: przed weekendem (odcięcie przed początkiem rundy) oraz przed finałem (dopuszczone tylko wcześniej rozegrane, niefinałowe sesje tej kategorii). Faktyczna lista finałowa i wyniki finału służą wyłącznie ocenie. Daty sesji nie są historycznymi timestampami publikacji. Warunki celu nie są znane przed weekendem, a przed finałem pochodzą z wcześniejszych sesji, nie z docelowego finału. Stan historycznej bazy i kalendarza odtwarzany jest z aktualnego snapshotu, nie z archiwalnych wersji bazy.

`production` jest historyczną nazwą punktu odniesienia: wywołuje dawny builder, kalibrację i symulację z zachowaniem puli max 30 i progu confidence 35. `production+preseason` dodatkowo odtwarza lokalną propozycję fallbacku poprzedniego sezonu. `last-qualifier` to pomocniczy naiwny benchmark dostępny tylko po kwalifikacjach. Prognozę zwycięzcy oceniamy na podstawie największego Win Probability (nie Podium Probability). Aktualny publiczny model `pace-risk-win-v1` używa wspólnego `RacePredictionModel`, a w runnerze odpowiada mu `category-profile` (ContextTrackHeavy dla EM, RecentRisk dla EW).

Modele badawcze nie używają Ratingu ani złożonego Consistency. Potential opiera się na 5 ostatnich rundach w oknie 550 dni; warianty lokalne dodatkowo wykorzystują starsze przejazdy na trasie, z malejącą wagą, oraz niewielki bonus za czyste wysokie miejsca w finałach. DNF i wykryte incydenty mogą dostarczyć dowodów tempa wyłącznie z co najmniej trzech użytecznych sektorów, ze zmniejszoną wagą. Nieukończenie i incydent kończący się klasyfikacją mają osobne rozkłady; DNS/DSQ nie są dowodami wypadku. Ryzyko jest estymowane względem historycznych ekspozycji i priorów kategorii. Rozrzut czystego tempa pochodzi z obserwowanych Pace, nie z Consistency. Symulacja obejmuje osobny los DNF oraz stratę przy incydencie kończącym się klasyfikacją. Nie ma pewności uczestnictwa, dopóki brak listy startowej.

- `RecentOnly`, `RecentRisk`: sama aktualna forma, bez/z ryzykiem.
- `TrackRisk`, `TrackHeavy`: umiarkowana/silna waga historii trasy.
- `MeanTrackRisk`: bez podbicia potencjału z górnej części rozkładu czystego tempa.
- `ContextRisk`, `ContextTrackHeavy`: historia trasy, kontekst WCH, znane warunki, presja generalki WC według bieżących punktów i systemu punktowego oraz mały bonus niedawnych tytułów WCH.
- `WeekendHeavy`: większa waga aktualnych sesji niefinałowych.
- `Roster-ContextRisk`, `Roster-WeekendHeavy`: odpowiednie modele z pulą ograniczoną do uczestników znanych z wcześniejszych sesji (jeśli jest dostępny wystarczający roster).
- `ContextRisk-same-field`: kontrola na identycznych kandydatach co produkcja, wyłącznie gdy produkcja ma prognozę.

Wspólna pula eksperymentalna obejmuje do 30 riderów na kategorię wybranych wg Potential, a nie Ratingu. Kandydatów rzeczywiście nieobecnych w finale nie usuwa się po poznaniu wyników. `results.json` zawiera każdą prognozę, rozkłady, rzeczywistego zwycięzcę, trafność, pokrycie puli, Brier dla zwycięstwa i multiclass log loss (epsilon 1e-6). Brak prognozy i zwycięzca spoza puli są liczone jako nietrafienie. Wybór wariantu według trafności zwycięzcy, następnie log loss na latach 2021–2024; lata 2025–2026 są niezależnym chronologicznym sprawdzianem. Rozdzielnie raportujemy oba momenty predykcji, by nie traktować dwóch prognoz tego samego finału jako niezależnych wyścigów.

Runner służy badaniom i weryfikacji wspólnego kodu produkcyjnego; nie zapisuje nic do Supabase. Snapshot i raporty pozostają w ignorowanym katalogu artefaktów. Dla wcześniejszego zamrożonego snapshotu, który nie zawierał `season_final_points`, dodaj `--legacy-points-snapshot`. Nowe odczyty używają faktycznych reguł finału sezonu.

Raport z wyboru modelu można wygenerować poleceniem `pwsh -File tools/Report-RaceWinExperiment.ps1`. Potwierdzenie wybranego modelu przy produkcyjnej liczbie iteracji, bez ponownego wyboru na holdoucie:

```powershell
dotnet run --project tools/racetrace-api.PodiumBacktest -c Release -- --race-win-experiment --api racetrace-api --output artifacts/race-win-experiment --iterations 50000 --offline --models production,production+preseason,Roster-WeekendHeavy,main-qualifier --result-name confirmation-50000.json
```

`main-qualifier` jest dodatkową kontrolą po kwalifikacjach: wybiera półfinał, jeśli dostępny, w przeciwnym razie pierwsze kwalifikacje (Q1), a nie Q2 dla zawodników z drugiej szansy. Nie uczestniczy w doborze wariantu Potential/Risk.

Weryfikacja wspólnego produkcyjnego modelu na obu kategoriach oraz próba prawdziwego serwisu na danym momencie (wyłącznie odczyt bazy):

```powershell
dotnet run --project tools/racetrace-api.PodiumBacktest -c Release -- --race-win-experiment --api racetrace-api --output artifacts/race-win-experiment --iterations 20000 --models category-profile,ContextTrackHeavy,RecentRisk --result-name profile-regression.json
dotnet run --project tools/racetrace-api.PodiumBacktest -c Release -- --race-win-experiment --check-service --api racetrace-api --output artifacts/race-win-experiment --season 2026 --round 38 --as-of 2026-10-10T12:00:00Z --result-name service-2026-finale
```
