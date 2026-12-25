# Predykcje zwycięzcy i Fantasy

Publiczny Win Predictor i Fantasy korzystają z tych samych wejść sportowych, ale mają niezależne modele. Win Predictor jest prognozą zwycięstwa warunkową dla wybranej puli, nie gwarancją startu ani wyniku. Fantasy nadal używa dotychczasowego silnika rozkładu miejsc i kalibracji punktów.

## Win Predictor

Prognoza używa pakietów wejściowych rankingu (`get_ranking_input_packages` bez surowych splitów), nie zapisanych wcześniej prognoz ani ocen. Dla każdej sesji, której brakuje, pobiera pełną stawkę i splity przez `get_ranking_data`; nie łączy dwóch źródeł w jednej sesji. Zachowuje też incydenty przejazdów bez liczbowego Pace (np. DNF). Zmiana modelu nadal nie wymaga przebudowy pakietów.

Endpoint `GET /api/v1/podium-predictor` zachowuje adres i istniejące pola odpowiedzi, ale zwraca model `pace-risk-win-v1` posortowany według `winProbability`. UI pokazuje Potential, Risk i Win. Zwracamy do 10 riderów z maksymalnie 30 symulowanych; suma prawdopodobieństw widocznych riderów może być mniejsza niż 100%. Fantasy pozostaje na `ridge-monte-carlo-v1`, a jego fingerprint nie zależy od nowego modelu.

`RacePredictionInputs` używa pełnego pola sesji danej kategorii oraz istniejącego kalkulatora Pace i detektora incydentów. Historyczne sesje WC/WCH muszą pochodzić sprzed rundy docelowej. Z bieżącego weekendu mogą wejść wyłącznie wyniki niefinałowe dostępne do daty obliczenia, nie później niż w dniu finału. Nieznane daty nie stanowią dowodu. DNS i DSQ nie są klasyfikowane jako wypadki; DNF stanowi osobną ekspozycję. Przejazd z incydentem/DNF dostarcza dowodu tempa tylko z co najmniej trzech poprawnych lub odzyskanych sektorów, ze zmniejszoną wagą. Nie wykorzystujemy Ratingu, Consistency, danych zdrowotnych ani docelowego finału.

`RacePredictionModel` korzysta z wariantów przebadanych chronologicznie:

- Elite Men: `ContextTrackHeavy`. Umiarkowana świeżość pięciu ostatnich rund (do 550 dni), silniejsze dopasowanie do historii trasy (zanik 730 dni), niewielki bonus za czyste wysokie lokaty oraz niedawne tytuły WCH. Ryzyko WCH jest mnożone przez 1,25, a presja generalki WC zwiększa je do 35%; presja dotyczy ostatnich trzech rund, punktów wyłącznie bieżącego WC oraz liczby punktów możliwych do zdobycia zgodnie z regułami sezonu, w tym bonusami finału sezonu.
- Elite Women: `RecentRisk`. Ten wariant opiera Potential na aktualnych przejazdach i ryzyku, bez osobnego podbicia historii trasy lub kontekstu tytułowego. Historia trasy jest używana w pomocniczym wyborze wspólnej puli kandydatów przez ten sam wariant `TrackRisk`, jak w badaniu, ale nie w końcowych ocenach kobiet.

Potential (0–100) to ważona średnia ostatnich rund z dodatkiem 35% różnicy między 75. percentylem i średnią, z łagodnym shrinkage'em do prioru 65. Wczesny sezon nie jest osobnym rankingiem poprzedniego sezonu; poprzednie rundy tylko uzupełniają dowody. Sesje kwalifikacyjne mają mniejszą wagę od finałów, a dostępne wyniki bieżącego weekendu aktualizują Potential. Kolejność dowodów tego samego dnia wynika z `session_order` (z fallbackiem kolejności etapów), nie z kolejności wierszy zwróconych przez bazę; warunki celu pochodzą z ostatniej dostępnej sesji sprzed finału. Risk to suma prawdopodobieństwa incydentu w sklasyfikowanym przejeździe i DNF. Estymacja używa malejącej wagi historycznych ekspozycji (365 dni) oraz priorów kategorii, a dla mężczyzn również historii trasy. DNS/DSQ nie podnoszą risk.

`RacePredictionModel.Simulate` wykonuje 50 000 iteracji z seedem 20260824; tempo czystego przejazdu ma rozrzut z historii Pace. Los DNF wyklucza z zajmowania pozycji punktowanej, a pozostały incydent obniża performance o `12 + 15 × |N(0,1)|`. Win Probability, Podium Probability i Top 5 to częstości z symulacji. Dla średniej pozycji DNF ma umowną pozycję za całą pulą kandydatów. Nie modelujemy rzeczywistych sekund przejazdu.

`potential` i `risk` są nowymi polami, `dnfProbability` rozdziela składniki ryzyka; każde prawdopodobieństwo JSON jest w skali 0–100. Starsze `predictionScore` i `expectedPerformance` są aliasami Potential. `currentSeasonRating` i `previousSeasonRating` mają wartość null, ponieważ Rating nie jest liczony dla prognozy. `lastTrackPace` zwraca ważony dowód lokalnego tempa, gdy jest używany; `confidence` opisuje ilość danych wejściowych prognozy (nie jest to Confidence rankingu). Model ma własny wpis katalogu obliczeń zależny od Pace. Odczyt używa jednego zwartego pakietu wejść wybranych sesji oraz kalendarza i metadanych; nie przebudowuje preagregacji ani nie zapisuje danych.

Backtest: 54 rund WC/WCH, 108 finałów EM/EW z lat 2021–2026. Dobór wariantów i porównania są dostępne w narzędziu `tools/racetrace-api.PodiumBacktest` (tryb `--race-win-experiment`, opis w jego README). Wybrane profile w tym wdrożeniu preferują trafienie zwycięzcy w podziale na kategorie z uwzględnieniem sprawdzianu 2025–2026, dlatego nie traktujemy wyników jako niezależnej przyszłej walidacji tego wyboru. Raporty i snapshoty pozostają w ignorowanym katalogu artefaktów. Wcześniejszy [raport](archive/podium-backtest-2026-09-15.md) opisuje historyczny silnik, a nie aktualną skuteczność.

## Fantasy: reguły i punkty

`FantasyRuleCatalog` rejestruje zweryfikowane reguły dla 2026: `pinkbike-dh-2026-v1`. Nieznany sezon nie dostaje automatycznie punktacji 2026. `FantasyRules2026` przechowuje pełne, odrębne tabele finałów mężczyzn (30 pozycji) i kobiet (15), bonus Q1 100/75/50 oraz skład 4 mężczyzn + 2 kobiety za 1 500 000 USD. Źródła oficjalnej grafiki i zasad są zapisane w tej klasie; punktów nie interpoluje się z samych miejsc podium.

`FantasyRacePrediction` pozostaje adapterem modelu `ridge-monte-carlo-v1` (`PodiumPredictionFeatureBuilder`, `PodiumPredictionCalibration`, `MonteCarloRaceSimulator`), a nie nowym kalkulatorem tempa. Przygotowanie historii wyłącza target weekend i późniejsze dane. Historyczne symulacje mają 10 000 iteracji, bieżąca prognoza 50 000. Kalibracja `fantasy-empirical-blend-v3` osobno dla kategorii i etapu miesza rozkład silnika z modelem wymiennych riderów. Wymaga co najmniej dwóch historycznych wydarzeń, a współczynnik mieszania wybiera z siatki 0–1 co 0,01 przez minimalizację log-loss na wcześniejszych obserwacjach.

W modelu bazowym liczba sklasyfikowanych ma rozkład dwumianowy z historycznym udziałem niepunktujących `q`; prawdopodobieństwo pozycji `k` dla ridera wynosi `P(K≥k)/N`. Pozostała masa reprezentuje wynik niepunktujący. Kalibracja zachowuje sumę prawdopodobieństw i ograniczenie obsady miejsc; nie dodaje niezależnej szansy wygranej każdemu zawodnikowi.

Predicted Points to `suma P(miejsce) × punkty`, osobno dla finału i bonusu Q1, następnie razem. Predicted Position jest oczekiwanym miejscem warunkowo przy klasyfikacji, a Value relacją prognozowanych punktów do ceny. Nie są to oficjalne punkty ani procent szans na opłacalność. Reguły DNS/DSQ dotyczące bonusu nie mają tak mocnego potwierdzenia źródłowego jak sprawdzony przykład DNF z wcześniejszym bonusem Q1; niejednoznaczne historyczne przypadki są wyłączane z oceny łącznych punktów.

## Best Team i dostępność zawodników

`FantasyOptimizer` rozważa wszystkie pary kobiet i czwórki mężczyzn; najlepsza dopuszczalna para w pozostałym budżecie jest wyszukiwana przez prefiksy cenowe. To dokładne maksimum sumy EV dla dostarczonych kandydatów, nie greedy według Value i nie gwarancja najlepszego rzeczywistego składu.

Kandydat potrzebuje ceny, jednoznacznego mapowania i prognozy. `entryStatus` opisuje wyłącznie zgłoszenie do rundy zwróconej w odpowiedzi Fantasy: `unknown`, `entered` lub `not_entered`. `unknown` nie wyklucza z Best Team. Tylko potwierdzony brak zgłoszenia (`not_entered`) wyklucza ridera; nie zmienia jego prognozowanych punktów ani parametrów silnika.

Dla rundy live `FantasyTrainingParticipants` używa opublikowanego rosteru Timed Training ChronoRace albo startlisty odpowiedniej fazy Tissot. Jednoznaczne dopasowanie w kategorii potwierdza `entered`, ale nie faktyczny start. Brak na rosterze daje `unknown`. Dowód musi pasować do kontekstu bieżącej rundy, mieć źródło HTTPS i czas nie starszy niż 24 h ani przyszły. Lista administracyjna w `Fantasy:Events[roundId]` wymaga źródła HTTPS oraz aktualnego `StartListFetchedAtUtc`; dopiero jawne `StartListIsComplete=true` pozwala traktować brak jako `not_entered`. Nie używamy samych wyników, DNS/DNF/DSQ ani katalogu cen jako potwierdzenia zgłoszenia. Nie ma globalnego statusu ridera ani nowej tabeli dublującej te dowody. `started` i `withdrawn` nie są emitowane bez odpowiedniego potwierdzenia ze źródła.

Importerzy nie mapują, nie przechowują i nie używają wskaźników zdrowotnych. Pinkbike jest źródłem cen, identyfikatorów i punktów; hash snapshotu obejmuje wyłącznie znormalizowane dozwolone dane, nie pełną stronę. Mieszana odpowiedź zewnętrzna może zawierać dodatkowe pola: są ignorowane, nie stanowią dowodów uczestnictwa i nie są zapisywane jako surowy HTML. Wersja danych prywatnych snapshotów `dataVersion: 1` oddziela nowy format od starych artefaktów; starsze katalogi/prognozy nie są używane, dopóki nie zostaną oczyszczone lub odtworzone. Zmiana ta wymaga skoordynowanego wdrożenia API i frontendu oraz zatwierdzonej procedury z [DATA_PIPELINE.md](DATA_PIPELINE.md).

## Synchronizacja cen i ręczny import

`PinkbikeFantasyImporter` najpierw próbuje zwykłego HTTP oficjalnej strony Athletes. Pobranie lub wstępna walidacja może uruchomić fallback do odizolowanego headless Chromium. HTTP ma najwyżej 10 s i jedną trzecią wspólnego budżetu operacji; anulowanie nie uruchamia fallbacku. Błąd mapowania lub zapisu nie pobiera strony ponownie. Obie ścieżki używają tego samego parsera osadzonego `aAthletesKeyed`, walidacji i mapowania.

Nie korzystamy z osobistego profilu przeglądarki, rozwiązywania CAPTCHA ani udawania, że strona weryfikacyjna jest katalogiem. Pinkbike może blokować obie ścieżki; błąd zachowuje ostatni poprawny snapshot i jego prawdziwy czas pozyskania. Dostępności źródła nie gwarantuje sam kod.

Po buildzie API przeglądarkę instaluje się dla konta usługi:

```powershell
dotnet build racetrace-api/racetrace-api.csproj -c Release
pwsh racetrace-api/bin/Release/net10.0/playwright.ps1 install chromium
```

Na Linux potrzebne są również zależności systemowe Chromium. Po aktualizacji Playwright może być potrzebna ponowna instalacja; publikacja DLL sama nie dostarcza przeglądarki.

Administrator może wysłać świeży, niezmieniony zapis strony z JSON-em jako body `POST /api/admin/fantasy/sync-html`, `Content-Type: text/html`, do 8 MB. To jawny import HTML, nie CSV ani obrazka. Parser sprawdza strukturę, sezon, ceny i nadmierny spadek liczby riderów, ale nie potwierdza kryptograficznie pochodzenia pliku. `sync-html` zapisuje snapshot bez natychmiastowego przeliczenia składu; następnie wywołuje się `POST /api/admin/fantasy/prepare`. Automatyczny import można uruchomić przez `POST /api/admin/fantasy/sync?prepare=true`.

## Przygotowanie, trwałość i wiele instancji

API nie odpytuje Pinkbike ani nie odświeża prognoz Fantasy w tle. Publiczne GET-y nie uruchamiają scrapingu ani symulacji. Import cen i przygotowanie prognoz uruchamia administrator przez wymienione wyżej endpointy. `Fantasy:SyncInterval` określa wyłącznie próg świeżości prognozy (domyślnie 6 h), a nie harmonogram zadań.

Domyślne lokalne snapshoty znajdują się w ignorowanym `App_Data/Fantasy`; wdrożenie wymaga trwałego wolumenu i kopii zapasowej. Upływ interwału sam nie kasuje zgodnej prognozy. Zmiana rundy, modelu, reguł, konfiguracji startowej albo rewizji źródła ją unieważnia. Starsze ceny mogą zostać użyte z ostrzeżeniem wyłącznie dla tej samej rundy. Przy wyłączonej spójności rewizji stosowany jest starszy kontrolny fingerprint liczebności i najnowszych aktualizacji źródeł, cache'owany przez 60 s; nie jest to gwarancja wykrycia dowolnej zmiany źle utrzymywanego `updated_at`.

`Fantasy:DistributedCoordinationEnabled` domyślnie jest wyłączone. Wymaga jawnego wdrożenia `20261010210124_fantasy_job_coordination.sql` i zgodnej flagi na wszystkich workerach oraz czytelnikach. W tym trybie snapshoty trafiają do PostgreSQL, a lease z rosnącym fencing tokenem chroni publikację: domyślnie 2 min z heartbeat co 30 s. Pobieranie zewnętrzne i obliczenia są poza transakcją; walidacja własności, publikacja i zakończenie współdzielą transakcję. Nieaktualny worker nie może nadpisać następcy.

Admin endpointy przyjmują opcjonalny `Idempotency-Key` długości 1–180 drukowalnych znaków. Wspólny cykl nie wykonuje ponownie zakończonej publikacji; konflikt zwraca 409. Nie gwarantuje to jednokrotnego pobrania HTTP po awarii. Prywatne `racetrace_jobs.leases` i `runs` przechowują dzierżawy i historię zakończeń. Usunięcie historii zakończeń usuwa idempotencję tych identyfikatorów.

Lokalna historia nie jest automatycznie przenoszona do bazy. Przed przełączeniem trzeba przygotować i sprawdzić wspólny snapshot, zachować pliki do rollbacku i nie mieszać trybów za jednym load balancerem. Powrót flagi przywraca lokalne pliki, nie najnowszy snapshot bazy. Bez trybu rozproszonego blokady są lokalne dla procesu, więc nie należy uruchamiać konkurujących synchronizatorów nad jednym katalogiem.

Przygotowane artefakty zachowują fingerprint zależności, konfigurację kalibracji, wersję modelu, czas obliczenia, cutoff danych i seed/liczbę symulacji. Stare prognozy bez takiego fingerprintu nie otrzymują fikcyjnego pochodzenia; włączenie nowych mechanizmów wymaga ponownego przygotowania prognoz, nie ponownego importu wszystkich wyników sportowych.

## Interpretacja i badania

Dokładność optimizera nie dowodzi jakości prognozy. Skuteczność ocenia się chronologicznie, bez danych target weekendu w treningu. Backtest budżetu wymaga rzeczywistego kompletnego snapshotu cen dostępnego przed startem, a dzisiejszy import historycznych cen nie dowodzi ich ówczesnej dostępności. Brak takich cen oznacza ocenę samych prognoz, nie salary optimization, oracle ani regret.

Historyczne wyniki są w [raporcie Fantasy](archive/fantasy-backtest-2026-09-16.md). To niewielka, współzależna próba zdarzeń, nie bieżący certyfikat trafności. Parametry i wersje sportowych metryk opisuje [ALGORITHMS.md](ALGORITHMS.md); transport, tokeny i kontrakty — [API.md](API.md).
