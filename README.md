# YouTube Digest – Azure Functions (.NET 10, isolated worker)

Co godzinę sprawdza wybrane kanały YouTube, streszcza nowe filmy i wysyła powiadomienie (Telegram albo WhatsApp przez CallMeBot), jeśli film jest istotny.

## Przepływ

```
Timer (co godzinę)
  └─ RSS kanałów (youtube.com/feeds/videos.xml)      – darmowe, bez klucza
       └─ nowe filmy (stan w Azure Table Storage)
            ├─ Supadata: transkrypcja (mode=native)    – 1 kredyt / film
            │    └─ Claude Haiku: streszczenie + ocena 1–10 (z kontrolą budżetu)
            └─ brak transkrypcji / budżetu / Supadata leży
                 └─ Gemini: link do filmu → streszczenie (zapasowo, opcjonalnie)
       └─ ocena ≥ progu → powiadomienie
```

## Co jest w środku

| Plik | Rola |
|---|---|
| `Functions/YouTubeDigestFunction.cs` | Główna logika uruchamiana przez timer |
| `Services/RssFeedReader.cs` | Odczyt RSS kanału |
| `Services/StateStore.cs` | Tabele `DigestVideos` (stan filmów) i `DigestBudget` (wydatki w miesiącu) |
| `Services/BudgetGuard.cs` | Szacunek kosztu przed wywołaniem, licznik z `usage`, ostrzeżenie przy 80%, blokada po przekroczeniu |
| `Services/Transcripts/SupadataTranscriptProvider.cs` | Transkrypcje (206 = brak napisów, 5xx = błąd przejściowy) |
| `Services/Summarization/ClaudeSummarizer.cs` | Claude Messages API |
| `Services/Summarization/GeminiVideoSummarizer.cs` | Zapasowo: Gemini z linkiem do filmu |
| `Services/Summarization/PromptBuilder.cs` | Wspólny prompt i parsowanie JSON-a z odpowiedzi |
| `Services/Notifications/Notifiers.cs` | Telegram i CallMeBot |
| `Program.cs` | DI, HttpClienty z Polly (`AddStandardResilienceHandler`) |

Zachowania warte uwagi:

- **Pierwsze uruchomienie dla kanału** zapamiętuje istniejące filmy jako `Seeded` i ich nie streszcza – nie dostaniesz 15 powiadomień naraz.
- **Shorts** są pomijane (`Digest__SkipShorts`).
- **Maks. `MaxVideosPerRun` filmów na przebieg** – reszta poczeka do następnej godziny (ochrona przed timeoutem i kosztami).
- **Nieudany film** jest ponawiany do `MaxAttemptsPerVideo` razy, potem `Failed` + powiadomienie. Uwaga: Supadata liczy 1 kredyt także za odpowiedź „brak napisów”.
- **Brak budżetu** nie zużywa prób – film czeka (albo idzie do Gemini, jeśli skonfigurowany).

## Uruchomienie lokalne

1. Zainstaluj Azure Functions Core Tools v4 i Azurite (`npm i -g azurite`, potem `azurite`).
2. `cp local.settings.json.example local.settings.json` i uzupełnij klucze oraz ID kanałów.
   - ID kanału (zaczyna się od `UC`): na stronie kanału → Udostępnij → Kopiuj identyfikator kanału, albo w źródle strony `channel_id`.
3. Na czas testów ustaw `"DigestSchedule": "0 */1 * * * *"` (co minutę), potem wróć do co godzinę.
4. `dotnet restore && func start`

Pierwszy przebieg tylko „zaseeduje” kanały. Żeby przetestować streszczanie, usuń w Azurite (np. Azure Storage Explorer) jeden wiersz z tabeli `DigestVideos` albo zmień jego `Status` na `Pending`.

## Klucze

| Ustawienie | Skąd |
|---|---|
| `Secrets__AnthropicApiKey` | platform.claude.com → API Keys (osobno od subskrypcji Pro, min. doładowanie 5 USD) |
| `Secrets__SupadataApiKey` | supadata.ai → Dashboard (darmowe 100 kredytów / mies.) |
| `Secrets__GeminiApiKey` | aistudio.google.com → Get API key (opcjonalnie) |
| `Secrets__TelegramBotToken` / `TelegramChatId` | @BotFather → `/newbot`; chat id np. z @userinfobot. Napisz najpierw do swojego bota cokolwiek. |
| `Secrets__CallMeBotPhone` / `CallMeBotApiKey` | callmebot.com → instrukcja WhatsApp (tylko użytek osobisty) |

## Wdrożenie na Azure

```bash
az group create -n rg-youtube-digest -l polandcentral
az storage account create -n styoutubedigest<unikalne> -g rg-youtube-digest --sku Standard_LRS
az functionapp create -n func-youtube-digest-<unikalne> -g rg-youtube-digest \
  --storage-account styoutubedigest<unikalne> --flexconsumption-location polandcentral \
  --runtime dotnet-isolated --runtime-version 10.0
func azure functionapp publish func-youtube-digest-<unikalne>
```

Jeśli Flex Consumption nie jest dostępny w regionie, wybierz inny region (np. `westeurope`) albo zwykły plan Consumption.

Ustawienia z `local.settings.json` (oprócz `AzureWebJobsStorage` i `FUNCTIONS_WORKER_RUNTIME`) dodaj w Function App → Settings → Environment variables, **łącznie z `DigestSchedule`**.

Jeśli Function App używa tożsamości zamiast connection stringa do magazynu (`AzureWebJobsStorage__accountName`), nadaj tożsamości rolę **Storage Table Data Contributor** na koncie magazynu – kod obsługuje oba warianty.

### Klucze w Key Vault (zalecane)

1. Utwórz Key Vault, dodaj sekrety (np. `AnthropicApiKey`).
2. Włącz w Function App **System assigned managed identity** i nadaj jej rolę **Key Vault Secrets User** na Key Vaulcie.
3. W ustawieniach aplikacji wpisz referencję zamiast wartości:
   `Secrets__AnthropicApiKey = @Microsoft.KeyVault(VaultName=kv-youtube-digest;SecretName=AnthropicApiKey)`

## Kontrola kosztów – trzy warstwy

1. **Twardy limit w Claude Console** → Settings → Spend limits (np. 3 USD) i bez automatycznego doładowania. Chroni nawet przed błędem w kodzie.
2. **`BudgetGuard`** w funkcji (`Digest__MonthlyBudgetUsd`, domyślnie 2 USD): szacuje koszt przed wywołaniem, liczy faktyczny z `usage`, ostrzega przy 80%, blokuje po przekroczeniu.
3. **Ceny w ustawieniach** (`ClaudeInputPricePerMTok`, `ClaudeOutputPricePerMTok`) – zaktualizuj, jeśli zmienisz model. Transkrypcje są obcinane do 250k znaków, żeby zostać poniżej progu 100k tokenów, powyżej którego Haiku 5.5 jest droższy.

## Do sprawdzenia przed pierwszym uruchomieniem

Kod nie był kompilowany w tym środowisku – możliwe drobne poprawki po `dotnet build`. Sprawdź też:
- aktualne wersje pakietów (`dotnet list package --outdated`),
- nazwę modelu Gemini (`Digest__GeminiModel`) w dokumentacji Google,
- ceny modelu Claude na platform.claude.com/docs/en/about-claude/pricing.
