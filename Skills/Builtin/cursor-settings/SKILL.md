---
name: cursor-settings
description: Change Cat Cursor application settings such as sizes, sound volume, timers, and quiet modes.
triggers: размер сообщ, размер шрифт, прозрачн, громк, громче, тише, звук, настрой, перерыв, напомина, тихий режим, игрушк, клубок, скриншот, подсказк, message size, opacity, volume, settings, break, quiet, toy
---

# Cursor settings

Return changed settings in the `settings` field; leave `rule` and `style` null.
Return only fields the user asked to change.

Allowed fields:
- size: 36..150
- opacity: 0.3..1
- messageSize: 0.75..2.5
- soundVolume: 0.05..1
- sounds: boolean
- toy: none, yarn, mouse, feather, fish, any
- quietFullscreen, quietSystem, pauseBattery, pauseIdle, breakReminder, naps, hideTyping: boolean
- pauseAfter: 1..60
- breakAfter: 5..180
- breakReset: 1..10

Use the exact field names and values from the current state as a reference. Clamp requested numeric values to the allowed range, explain briefly what was changed in `answer`, and do not add unrelated fields.
