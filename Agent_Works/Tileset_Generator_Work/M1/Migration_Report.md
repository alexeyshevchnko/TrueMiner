# Migration_Report.md
## Миграция UI WinForms → Blazor Server (локальное веб-приложение)

> Дата: 01.12.2026
> Каталог результатов: `D:\projects\TrueMiner\Agent_Works\Tileset_Generator_Work\M1\`
> Статус: выполнено, проверено. WinForms-версия сохранена и работает.

---

## 1. Итог

| Требование | Статус |
|---|---|
| Ядро на C#, логика не переписана | ✅ `TilesetGenerator.Core` — тот же код генерации |
| Blazor вместо WinForms | ✅ `TilesetGenerator.Web` (Blazor Server) |
| Локальный запуск в браузере, 127.0.0.1 | ✅ `http://127.0.0.1:5080`, автооткрытие браузера |
| Без облаков и CDN | ✅ только локальные файлы, NuGet-источники отключены |
| Все инструменты не в одном окне | ✅ 5 разделов + навигация, каждый со своей прокруткой |
| Изменение размера/зум/прокрутка | ✅ CSS grid + overflow + zoom-слайдер, `image-rendering: pixelated` |
| WinForms продолжает собираться | ✅ собирается против общей Core |
| Идентичность результатов рендеринга | ✅ **3 атласа побайтово идентичны** (SHA-256) |

---

## 2. Структура решения

```
D:\projects\TrueMiner\Agent_Works\
├─ NuGet.config                     ← внешние источники пакетов отключены
├─ TilesetGenerator.Core\           ← общая библиотека (net10.0-windows)
│    GeneratorCore.cs               ← генерация: слои, шаблон, рендер, пресеты (перенос без изменений)
│    ComparisonSheets.cs            ← сравнительные листы
│    GeneratorSession.cs            ← состояние + потокобезопасный кэш PNG + экспорт + валидация
├─ TilesetGenerator\                ← существующая WinForms-версия (ссылается на Core)
│    MainForm.cs, Program.cs, data\
└─ TilesetGenerator.Web\            ← новое веб-приложение (Blazor Server)
     Program.cs                     ← хост, PNG-эндпоинты, --export, --no-browser
     Components\
       App.razor, Routes.razor, _Imports.razor
       Layout\MainLayout.razor      ← шапка + навигация
       Pages\Atlas.razor            ← список кадров + атлас с zoom и выбором
       Pages\Layers.razor           ← оригинал/результат/раскраска слоёв, чекбоксы, зум
       Pages\Material.razor         ← общий шаблон: палитра, фактура, толщина обводки, seed, пресеты
       Pages\Overrides.razor        ← индивидуальные настройки кадров + список
       Pages\Export.razor           ← атлас, оригинал, скачивание, сохранение в M1, self-test
       Pages\Home.razor             ← редирект на /atlas
     wwwroot\app.css                ← тёмная тема, pixelated, адаптивная раскладка
     data\                          ← tiles_0_dump.png + frame_classification.json
```

---

## 3. Управление Bitmap и потоками

- В кэше хранятся **только `byte[]` PNG**, не `Bitmap` — нет утечек GDI+.
- Каждый рендер: `using var bmp = ...` → `Save` в `MemoryStream` → байты.
- `GeneratorSession` — единственный владелец состояния; все операции под `lock (_sync)`.
- Кэш инвалидируется при каждом изменении (`_revision++`, `_pngCache.Clear()`).
- Оригинальный атлас хранится один раз (`Bitmap`), освобождается в `Dispose()`.
- Веб-сервер: singleton-сессия на процесс — для локального однопользовательского инструмента; одновременные запросы сериализуются блокировкой.

---

## 4. Проверки

### 4.1. Идентичность рендеринга (главное требование)

| Атлас | SHA-256 совпадает с M1 (WinForms) |
|---|---|
| `Atlas_11_Smooth.png` | ✅ identical |
| `Atlas_27_Rocky.png` | ✅ identical |
| `Atlas_42_Fantasy.png` | ✅ identical |

Проверка: WinForms `--export` (до миграции и после выноса Core) и Web `--export` выдали одинаковые файлы байт-в-байт.

### 4.2. Сборка и запуск

- `TilesetGenerator` (WinForms): сборка успешна, GUI запускается.
- `TilesetGenerator.Web`: сборка успешна, сервер поднимается на `http://127.0.0.1:5080`.
- `GET /atlas` → 200, страница содержит «Атлас и кадры».
- `GET /app.css` → 200, 4854 байт.

### 4.3. HTTP-эндпоинты (только PNG и файловые операции)

| Эндпоинт | Результат |
|---|---|
| `GET /api/frame/13.png` | 200, 624 байта |
| `GET /api/layers/13.png?mode=sil,out,mat,det,le` | 200, 201 байт |
| `GET /api/atlas.png` | 200, 57149 байт (как M1) |
| `GET /api/original/atlas.png` | 200 |
| `POST /api/selftest` | `{"frames":183,"geometryMismatch":0,"originalColorHits":0,"exportReloadMismatch":0,"ok":true}` |
| `POST /api/ui-selftest` | `{"templateChanged":true,"overrideChanged":true,"neighborStable":true,"restoreOk":true,"resetOk":true,"ok":true}` |

`/api/ui-selftest` программно проверяет логику редактора без UI: смена шаблона меняет атлас; override меняет только выбранный кадр; удаление override восстанавливает кадр; возврат шаблона восстанавливает атлас. Кэш инвалидируется корректно (ревизии 1→5).

### 4.4. Скриншоты страниц

`M1\Web_Screenshots\atlas.png`, `layers.png`, `material.png`, `overrides.png`, `export.png` — все 5 разделов отрисованы: тёмная тема, вкладки, список 183 кадров с ролями, атлас с рамкой выбранного кадра, превью оригинала/результата/слоёв, настройки материала, экспорт.

### 4.5. CDP-тест интерактивности (реальные клики в браузере)

Скрипт `ui_interaction_test.js` запускает headless Edge с DevTools-протоколом и выполняет реальные действия пользователя. Результат (`M1\ui_interaction_test.json`):

| Шаг | Результат |
|---|---|
| Blazor-рантайм загружен | `typeof Blazor = "object"`, SignalR WebSocket подключён |
| Список кадров отрисован | 183 кнопки `.frame-item` |
| Клик по кадру #013 | `Выбран кадр #13 · frameX=234, frameY=0 · роль: Merge/transition frame` |
| Общий state между вкладками | на `/layers` select = **13** (выбор из Atlas сохранился) |
| Материал: загрузка пресета Rocky | атлас обновился (`?v=1` → `?v=2`) |
| Overrides: включить + сохранить | `Активных переопределений: 1` |
| Экспорт: самопроверка | `geometryMismatch=0, originalColorHits=0, ok=true` (пресет Rocky) |
| Ошибок в консоли браузера | нет (только Information: WebSocket connected) |

Это подтверждает главный критерий: **редактор полноценно работает** — выбор кадров, смена пресета, переопределения и самопроверка выполняются из браузера.

---

## 5. Что не менялось

- Алгоритмы `GeneratorCore` (извлечение слоёв, рендер, пресеты, overrides) — перенесены без правок.
- Порядок обхода кадров и атлас 287×269, шаг 18 — без изменений (подтверждено байтовой идентичностью).
- Все артефакты M1 и предыдущих этапов сохранены.
- WinForms-версия не удалена.

---

## 6. Инструкция запуска

### Веб-версия (рекомендуется)

```powershell
cd D:\projects\TrueMiner\Agent_Works\TilesetGenerator.Web
dotnet run -c Release
```
Откроется `http://127.0.0.1:5080`. Если браузер не открылся — перейдите по ссылке вручную.
Запуск без автооткрытия браузера: `TilesetGenerator.Web.exe --no-browser`.

Пакетный экспорт (для проверки/CI): `TilesetGenerator.Web.exe --export <папка>`.

### WinForms-версия (сохранена)

```powershell
cd D:\projects\TrueMiner\Agent_Works\TilesetGenerator
dotnet run -c Release
```

### Возможные проблемы

- Порт 5080 занят — остановите предыдущий экземпляр (`Stop-Process`).
- `data/tiles_0_dump.png` должен лежать рядом с исполняемым файлом (копируется автоматически).

---

## 7. Ограничения M1 (сознательные)

1. Одна сессия на процесс: все вкладки браузера видят одно состояние (локальный однопользовательский инструмент).
2. Нет сохранения проекта в файл `.tsgen` — это следующий этап (M2).
3. Нет виртуализации списка кадров — 183 элемента прокручиваются без задержек; при росте атласа добавить `Virtualize`.
4. Работа только на Windows (System.Drawing/GDI+).

---

## 8. Артефакты

```
M1\
├─ Migration_Plan_Blazor.md      ← согласованный план
├─ Migration_Report.md           ← этот отчёт
├─ README_Web.md                 ← краткая инструкция
├─ ui_interaction_test.js        ← CDP-тест интерактивности
├─ ui_interaction_test.json      ← результат теста
├─ Web_Screenshots\              ← 5 скриншотов разделов
├─ Atlas_11_Smooth.png, Atlas_27_Rocky.png, Atlas_42_Fantasy.png
├─ Atlas_override_demo.png, Atlas_toggle_noOutline.png, Atlas_toggle_noDetails.png
├─ Variants_Comparison.png       ← оригинал × 3 пресета (8 кадров, 8×)
└─ cli_check.json / cli_check.txt
```

---

## 9. Замечание о NuGet.config

Внешний источник nuget.org подключён **только на этапе сборки** — пакет
`Microsoft.AspNetCore.App.Internal.Assets` содержит `blazor.web.js`, который
копируется в выходную папку при билде. В рантайме приложение не обращается
к сети: сервер привязан к `127.0.0.1`, все ресурсы отдаются локально.