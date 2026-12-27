---
name: pet-appearance
description: Change pet appearance, accessories, colors, and proportions.
triggers: шапк, шапку, шапочк, шляп, бантик, бант, ошейник, аксессуар, внешност, шерст, окрас, перекрас, цвет, красн, зелён, зелен, син, голуб, жёлт, желт, оранж, фиолет, розов, бел, чёрн, черн, сер, коричнев, крупнее, меньше, глаза, глаз, зрач, нос, ухо, уши, хвост, пушист, pattern, accessory, color, fur, eye, tail, ears
reference: references/colors.md
referenceTriggers: цвет, красн, зелён, зелен, син, голуб, жёлт, желт, оранж, фиолет, розов, бел, чёрн, черн, сер, коричнев, color, red, green, blue, yellow, orange, purple, pink, white, black, gray, grey, brown
---

# Pet appearance changes

Return the changes in the `style` field; leave `rule` and `settings` null.

Use the field names from the current application state. Return only fields that must change.
Allowed fields:
- accessory: none, collar, bow, santa
- accessoryColor, fur, fur2, eye, pupil, outline, inner, accent: hex RRGGBB without '#'
- word: string up to 10 characters
- pattern: solid, tabby, tuxedo, patches, points, spots
- pupilSize: 0.3..0.95
- eyeSize: 0.6..1.4
- outlineWidth: 0..2
- chub: 0.8..1.35
- head: 0.8..1.25
- ears: 0.5..1.5
- tail: 0.4..1.3
- fluff: 0.8..3

For a hat change return accessory "santa" together with the requested accessoryColor. When the user asks for a color by name, choose its hex value from the color reference and never reuse the current color instead of the requested one. Confirm the completed change briefly in `answer`.
