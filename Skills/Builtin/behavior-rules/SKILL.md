---
name: behavior-rules
description: Create a behavior rule that mutes pet sounds, advice, or visual effects in matching applications.
triggers: не мяук, не издава, не показывай, не давай, не прячь, скрой, правил, хук, когда играет, когда запущен, когда воспроиз, при запуске, замолчи, тихо, mute, silence, when i, dont, don't
---

# Behavior rules

Return one rule in `rule`; leave `settings` and `style` null.

Rule format:
{"when":{"appAny":["..."],"titleAny":["..."],"audioPlaying":true},"then":{"muteSounds":["voice-cat"],"muteAdvice":false,"hideEffects":false},"explanation":"..."}

`when` conditions:
- appAny: list of substrings of the process name
- titleAny: list of case-insensitive substrings of the window title
- audioPlaying: boolean; true only when the user wants the rule to depend on actual application audio playback
Include only conditions needed by the request, and at least one condition.

`then` actions:
- muteSounds: list of allowed values: all, tap, tap2, roll, purr, fall, voice-cat, voice-fox, voice-bunny, voice-bear, voice-dog, voice-picture
- muteAdvice: boolean
- hideEffects: boolean
Include only requested actions, and at least one action.

`explanation` is one short sentence in the user's language describing the rule. Do not write code. Confirm the saved rule briefly in `answer`.
