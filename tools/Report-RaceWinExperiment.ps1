param(
    [string]$InputPath = 'artifacts/race-win-experiment/results.json',
    [string]$OutputPath = 'artifacts/race-win-experiment/report.md'
)
$ErrorActionPreference = 'Stop'
$rows = @(Get-Content -LiteralPath $InputPath -Raw | ConvertFrom-Json)
function Key($row) { "$($row.roundId)/$($row.category)/$($row.phase)" }
function Stats($data) {
    $data = @($data)
    if (!$data.Count) { throw 'Empty evaluation group.' }
    $hits = @($data | Where-Object {$_.score.winnerHit}).Count
    [pscustomobject]@{
        N = $data.Count
        Forecasts = @($data | Where-Object {$_.score.forecast}).Count
        Coverage = @($data | Where-Object {$_.score.winnerInField}).Count
        Hits = $hits
        Accuracy = $hits / $data.Count
        Top3 = @($data | Where-Object {$_.score.winnerInTop3}).Count
        Podium = ($data.score.podiumInTop3 | Measure-Object -Sum).Sum / (3.0 * $data.Count)
        Brier = ($data.score.brier | Measure-Object -Average).Average
        LogLoss = ($data.score.logLoss | Measure-Object -Average).Average
        ActualWinnerProbability = ($data.score.actualWinProbability | Measure-Object -Average).Average
    }
}
function Pct($value) { '{0:P1}' -f $value }
function Num($value) { '{0:F3}' -f $value }
$byModel = @{}
foreach ($group in $rows | Group-Object model) { $byModel[$group.Name] = @($group.Group) }
$baseline = $byModel['production']
if (!$baseline) { throw 'No production replay.' }
$keys = @($baseline | ForEach-Object { Key $_ })
if (@($keys | Sort-Object -Unique).Count -ne $keys.Count) { throw 'Duplicate baseline forecasts.' }
$eligible = @($byModel.Keys | Where-Object { $_ -notin 'production','production+preseason','last-qualifier','main-qualifier','ContextRisk-same-field','category-profile' })
foreach ($name in $eligible) {
    if ($byModel[$name].Count -ne $baseline.Count) { throw "Coverage mismatch for $name" }
    $different = @(Compare-Object $keys @($byModel[$name] | ForEach-Object { Key $_ }))
    if ($different.Count) { throw "Different forecast keys for $name" }
}
$dev = @($eligible | ForEach-Object {
    $s = Stats @($byModel[$_] | Where-Object year -le 2024)
    [pscustomobject]@{ Model=$_; Accuracy=$s.Accuracy; LogLoss=$s.LogLoss }
} | Sort-Object @{e='Accuracy';Descending=$true}, @{e='LogLoss';Descending=$false},Model)
$chosen = $dev[0].Model
$lines = [System.Collections.Generic.List[string]]::new()
function Add([string]$value='') { $lines.Add($value) }
function Table($set, $title) {
    Add "### $title"
    Add
    Add '| Model | Prognozy / cele | Zwycięzca (trafienia) | Winner in Top 3 | Pokrycie zwycięzcy | Brier ↓ | Log loss ↓ |'
    Add '|---|---:|---:|---:|---:|---:|---:|'
    foreach ($group in $set | Group-Object model | Sort-Object Name) {
        $s = Stats $group.Group
        Add ('| {0} | {1}/{2} | {3}/{2} ({4}) | {5} | {6} | {7} | {8} |' -f $group.Name,$s.Forecasts,$s.N,$s.Hits,(Pct $s.Accuracy),(Pct ($s.Top3/$s.N)),(Pct ($s.Coverage/$s.N)),(Num $s.Brier),(Num $s.LogLoss))
    }
    Add
}
Add '# RaceTrace — Race Predictor: backtest 2021–2026'
Add
Add 'Doświadczenie offline, bez zmian API, algorytmu produkcyjnego i bazy. Dane ze współczesnego snapshotu Supabase. Model produkcyjny odtworzony przez jego rzeczywiste równania; lokalny wariant preseason jest osobnym punktem odniesienia. Bez używania przyszłych wyników, końcowej listy startowej i warunków docelowego finału. Prognozy po kwalifikacjach używają wyłącznie już rozegranych sesji sprzed finału.'
Add
Add ("Zakres: {0} rund, {1} finałów kategorii EM/EW, {2} momentów prognozy. Model wybierany na latach 2021–2024 wg trafień zwycięzcy i log loss przy remisie; 2025–2026 to holdout. Dwa momenty oceny jednego finału nie są niezależnymi wyścigami." -f @($baseline.roundId | Sort-Object -Unique).Count,($baseline.Count/2),$baseline.Count)
Add
Add "**Wybrany wariant na danych development: $chosen**."
Add
Add 'Brak prognozy to brak trafienia. Zwycięzca spoza puli otrzymuje zerowe prawdopodobieństwo (epsilon 1e-6 do log loss). Brier jest wieloklasową sumą błędów kwadratowych, uśrednioną po wyścigach; log loss to ujemny logarytm szans rzeczywistego zwycięzcy. Niższe = lepsze. Winner in Top 3 oznacza prawdziwego zwycięzcę wśród trzech typów według Win Probability.'
Add
foreach ($phase in 'pre-weekend','pre-final') {
    Add "## $phase"
    Add
    Table @($rows | Where-Object {$_.phase -eq $phase -and $_.year -le 2024}) 'Development 2021–2024'
    Table @($rows | Where-Object {$_.phase -eq $phase -and $_.year -ge 2025}) 'Holdout 2025–2026'
    Table @($rows | Where-Object {$_.phase -eq $phase}) 'Wszystkie lata'
    $paired = @($baseline | Where-Object {$_.phase -eq $phase -and $_.year -ge 2025 -and $_.score.forecast} | ForEach-Object { Key $_ })
    Table @($rows | Where-Object {$_.model -in 'production','production+preseason',$chosen,'ContextRisk-same-field' -and (Key $_) -in $paired}) 'Holdout — tylko wspólne cele z produkcyjną prognozą'
}
Add '## Wyniki roczne — wybrany model i produkcja'
Add
Add '| Rok | Moment | Finały | Obecny: trafienia | Obecny + preseason: trafienia | Wybrany: trafienia | Wybrany: Brier |'
Add '|---|---|---:|---:|---:|---:|---:|'
foreach ($year in 2021..2026) {
    foreach ($phase in 'pre-weekend','pre-final') {
        $s=Stats @($byModel['production'] | Where-Object {$_.year -eq $year -and $_.phase -eq $phase})
        $p=Stats @($byModel['production+preseason'] | Where-Object {$_.year -eq $year -and $_.phase -eq $phase})
        $a=Stats @($byModel[$chosen] | Where-Object {$_.year -eq $year -and $_.phase -eq $phase})
        Add ('| {0} | {1} | {2} | {3} | {4} | {5} | {6} |' -f $year,$phase,$s.N,$s.Hits,$p.Hits,$a.Hits,(Num $a.Brier))
    }
}
Add
Add '## Rozbicie według kategorii i rodzaju rundy (holdout)'
Add
foreach ($phase in 'pre-weekend','pre-final') {
    foreach ($category in 'EM','EW') {
        foreach ($wch in $false,$true) {
            $set = @($rows | Where-Object {$_.year -ge 2025 -and $_.phase -eq $phase -and $_.category -eq $category -and $_.wch -eq $wch -and $_.model -in 'production','production+preseason',$chosen})
            if ($set.Count) { Table $set "$phase $category $(if($wch){'WCH'}else{'WC'})" }
        }
    }
}
Add '## Szczegóły każdego finału'
Add
$chosenRows = @{}
foreach ($row in $byModel[$chosen]) { $chosenRows[(Key $row)]=$row }
$preseasonRows = @{}
foreach ($row in $byModel['production+preseason']) { $preseasonRows[(Key $row)]=$row }
Add '| Sezon | Venue | Klasa | Kat. | Moment | Zwycięzca | Typ produkcji | Typ z fallbackiem | Typ wybrany | Trafiony? | P(zwycięzcy) |'
Add '|---|---|---|---|---|---|---|---|---|---|---:|'
foreach ($row in $baseline) {
    $c = $chosenRows[(Key $row)]
    $p = $preseasonRows[(Key $row)]
    Add ('| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} | {10} |' -f $row.year,$row.venue,('WC','WCH')[[int]$row.wch],$row.category,$row.phase,$row.winner,($row.favorite ?? '—'),($p.favorite ?? '—'),($c.favorite ?? '—'),('nie','TAK')[[int]$c.score.winnerHit],(Pct $c.score.actualWinProbability))
}
Add
Add 'Interpretacja: zgłoszenia i przyczyny incydentów nie są historycznie w pełni potwierdzone. Nieobecny na starcie zawodnik w puli jest ograniczeniem danych, nie powodem do usunięcia go po zobaczeniu finału. Oceny nie są gwarancją przyszłej trafności. Więcej szczegółów: tools/racetrace-api.PodiumBacktest/README.md.'
$lines | Set-Content -LiteralPath $OutputPath -Encoding utf8
Write-Output "Selected: $chosen. Report: $OutputPath"
