# Cat Cursor Assistant Plugin

Локальный плагин-помощник для Windows-версии [Cat Cursor](https://github.com/PhysicistLeon/cat-cursor).

## Что делает

Плагин запускается Cat Cursor как отдельный процесс, наблюдает активное окно (приложение и заголовок), периодически отправляет накопленную активность в локальную LLM по OpenAI-совместимому API и ведёт markdown-wiki в папке `assistant/wiki` внутри данных приложения. Если модель считает уместным, плагин отправляет короткий совет, который Cat Cursor показывает в облачке котика.

- Работает только с указанным локальным LLM endpoint.
- Активность пишется в `assistant/activity/*.jsonl`.
- Wiki пишется в `assistant/wiki/YYYY-MM-DD.md`.
- Скриншоты можно отключить в настройках Cat Cursor; при включении они отправляются только на локальный LLM.
- Модель должна поддерживать OpenAI Chat Completions; для режима со скриншотами — изображения в `image_url` (data URL).

## Сборка

Нужен .NET Framework 4.8 и .NET SDK:

```bash
dotnet build -c Release -o out
```

`out/CatCursor.Assistant.exe` кладётся в папку `plugins` рядом с `Cat Cursor.exe`.

## Конфигурация

Cat Cursor создаёт `assistant/config.json` и сам запускает плагин с параметрами `--config <path> --parent <pid>`.

```json
{
  "url": "http://127.0.0.1:8080/v1",
  "model": "qwen4-35b-a3b-gguf-iq4xs",
  "apiKey": "local",
  "wiki": "C:/Users/.../AppData/Roaming/Cat Cursor/assistant/wiki",
  "everyMinutes": 5,
  "screenshots": true,
  "parent": 1234
}
```

Для ручной проверки одного цикла:

```bash
CatCursor.Assistant.exe --config C:/path/config.json --once
```

## Правила поведения

Если пользователь в обычном сообщении просит изменить поведение питомца, например «не мяукай, когда играет YouTube», модель возвращает правило-хук, плагин проверяет его по белому списку и сохраняет в `assistant/rules.json`. Плагин сам проверяет активное окно, заголовок и реальное воспроизведение звука процессом через WASAPI и отправляет хосту текущее состояние `hookState`.

Условия: `appAny`, `titleAny`, `audioPlaying`. Действия: `muteSounds` (голоса и звуки или `all`), `muteAdvice`, `hideEffects`. Произвольный код не создаётся и не исполняется.

В обычном сообщении модель также может вернуть поля `settings` и `style` с изменяемыми настройками приложения или внешности питомца (цвета `RRGGBB`, одежда `none/collar/bow/santa`, размеры и звук). Хост проверяет белый список полей и диапазоны перед применением.

## Протокол с Cat Cursor

Плагин пишет в `stdout` строки JSON:

```json
{"type":"say","text":"Короткий совет","seconds":10}
```

Для автоматического совета плагин также может передать `target` — экранные координаты `[left, top, right, bottom]` активного окна, чтобы Cat Cursor перекатил клубок в область, к которой относится совет.

Cat Cursor читает `stdout` и показывает текст в облачке, когда питомец не скрыт и не действует тихий режим. Ответы и ошибки LLM пишутся в `assistant/assistant.log`.

### Команды из меню клубка

Cat Cursor может прислать в `stdin` строку JSON:

```json
{"type":"ask","textB64":"base64 от UTF-8 текста вопроса"}
{"type":"ask","mode":"summary"}
```

Плагин отвечает строкой в `stdout`:

```json
{"type":"answer","text":"Ответ модели"}
```
