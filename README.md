# Week 7 – Домашна работа (Gemini Multimodal Vision)

Модификация на примерния проект от Week 7 (ASP.NET Core 8 Web API + Google Gemini) с три задачи: структуриран JSON изход, сравнение на модели и анализ на две изображения.

## Как се пуска

1. Отворете `GeminiVisionProject.sln` във Visual Studio.
2. Сложете API ключ (вижте секция „API ключ“ най-долу).
3. Стартирайте с **F5**. Браузърът отваря `http://localhost:5071`.
4. Интерфейсът има 3 таба – по един за всяка задача.

## Commit-и по задачи

| Commit | Съдържание |
|---|---|
| Начален код от примерния проект (Week 7) | Оригиналният проект |
| Задача 1: структуриран JSON изход | `generationConfig` с `responseMimeType = "application/json"` |
| Задача 2: сравнение на модели | `CompareModelsAsync`, `ElapsedMilliseconds`, брой думи/знаци |
| Задача 3: качване на две изображения | `compare-images`, две снимки в една заявка |
| Резервни модели, повторни опити, timeout… | Устойчивост при 404/429/503, смаляване на големи снимки |

## Променени файлове

| Файл | Промяна |
|---|---|
| `Models/GeminiModels.cs` | Нови: `GenerationConfig`, `DetectedObject`, `ImageInput`, `ModelComparisonResult`; `ImageAnalysisRequest.AdditionalImages`; нови полета в `ImageAnalysisResult` (`DetectedObjects`, `WordCount`, `CharacterCount`, `ImageCount`, `HttpStatusCode`, `FallbackFrom`); `GeminiOptions.ComparisonModels` и `ModelFallbacks` |
| `Services/IGeminiVisionService.cs` | `AnalyzeImageAsync(request, generationConfig, ct)` и нов `CompareModelsAsync` |
| `Services/GeminiVisionService.cs` | Изпраща `generationConfig`, парсва JSON масива, поддържа няколко изображения в една заявка, сравнява модели |
| `Controllers/VisionController.cs` | `analyze` (+ `jsonOutput`), нови `objects`, `compare-models`, `compare-images` |
| `wwwroot/index.html` | 3 таба – по един за всяка задача |
| `Program.cs` | По-дълъг timeout и зареждане на `appsettings.Local.json` |
| `appsettings.json` | `ComparisonModels`, `ModelFallbacks`, `MaxOutputTokens`, `RequestTimeoutSeconds` |
| `GeminiVisionApp.Tests/UnitTest1.cs` | 8 нови теста (Task1_*, Task2_*, Task3_*) |

## Задача 1 – Структуриран JSON изход

`AnalyzeImageAsync` приема параметър `GenerationConfig? generationConfig`. Когато той е подаден, в заявката към Gemini се добавя:

```json
"generationConfig": {
  "responseMimeType": "application/json",
  "responseSchema": { "type": "ARRAY", "items": { "type": "OBJECT",
    "properties": { "name", "category", "count", "color", "location", "confidence" } } }
}
```

Отговорът се парсва в `List<DetectedObject>` (`result.DetectedObjects`).

- UI: таб 1 → отметка „Структуриран JSON изход“ → таблица с обектите + суровия JSON.
- API: `POST /api/vision/analyze` с `jsonOutput=true` или `POST /api/vision/objects`, който връща само JSON масива.

## Задача 2 – Сравнение на модели

`POST /api/vision/compare-models` (полета `image`, `prompt`, `models` × 2). Моделите се изпълняват **последователно** с един и същ промпт и снимка. За всеки се връщат `ElapsedMilliseconds`, брой думи/знаци и пълният текст, а UI маркира най-бързия (⚡) и най-подробния (📝).

> **Ако gemini-2.5-pro връща 404 („no longer available to new users“):** Google вече дава 2.5 моделите само на потребители, които са ги използвали преди. Тогава сървърът автоматично пуска резервния модел от `Gemini:ModelFallbacks` (`gemini-2.5-pro` / `gemini-2.5-flash` → `gemini-3.8-flash` → `gemini-3.5-flash-lite` → `gemini-3.1-flash-lite` → `gemma-3-27b-it`). В таблицата пише „вместо …“ заедно с причината (404, изчерпана квота, претоварване).

### Резултати

`gemini-2.5-flash` и `gemini-2.5-pro` не са достъпни за нови API ключове (404 „no longer available to new users“), а Pro моделите имат квота 0 в безплатния план. Затова сравнението е направено с два безплатни модела от серия Gemini 3:

| Модел | ElapsedMilliseconds | Думи / знаци | Детайлност |
|---|---|---|---|
| gemini-3.1-flash-lite | 2082 ms | 28 думи / 185 знака | По-подробен – описва и двата края на кабела (OBD-II и RJ45) и предназначението му (диагностичен кабел) |
| gemini-3.5-flash-lite | **807 ms** | 21 думи / 137 знака | По-кратък – само цвят и двата конектора |

**Извод:** по-новият `gemini-3.5-flash-lite` отговаря около 2,5 пъти по-бързо (807 ms срещу 2082 ms), а `gemini-3.1-flash-lite` дава малко по-подробно описание (+33 % думи). И двата модела правилно разпознават, че на тестовата снимка няма ръкописен текст или таблица, и вместо това описват обекта.

## Задача 3 – Мулти-изображения

`POST /api/vision/compare-images` (полета `image1`, `image2`, `prompt`, `model`). Двете снимки се изпращат в **една** заявка като отделни `inline_data` части, всяка с етикет „Изображение 1:“ / „Изображение 2:“, за да може моделът да ги назовава в отговора.

UI: таб 3 → две полета за качване с преглед. Бутонът „Генерирай две примерни снимки с разлики“ създава две сцени с няколко разлики: преместен/уголемен кръг, сменен цвят на квадрата и триъгълник → звезда.

### Резултат

Тест с две екранни снимки на различни настолни приложения, модел `gemini-3.5-flash-lite`: отговор за **3747 ms**, `ImageCount = 2`. Моделът връща два отделни списъка – **прилики** (и двете са потребителски интерфейси на настолни програми под Windows, с прозорец с бутони за затваряне/минимизиране и с текстови полета и бутони) и **разлики** между двете приложения.

## Тестове

```
dotnet test
```

## API ключ

API ключът е в `GeminiVisionApp/appsettings.json` (`Gemini:ApiKey`), така че проектът работи веднага след изтегляне. Ако ключът е спрял да работи, сменете го с ваш ключ от aistudio.google.com/apikey – в `appsettings.json` или в нов файл `GeminiVisionApp/appsettings.Local.json` (той е в `.gitignore` и има предимство):

```json
{ "Gemini": { "ApiKey": "ВАШИЯТ_КЛЮЧ" } }
```
