# Mobile skins

A skin changes how the [mobile app](mobile-app.md)'s play screen looks: the body around the picture, the
buttons and where they are, separately for portrait and landscape. The app comes with four skins: **AcidBoy**
(its own look, drawn in code), **Classic** (a gray handheld drawn entirely with pictures), **Berry** (a body picture
with the buttons drawn in the skin's colors) and **AcidBoy Advance** (`advance`, a wide indigo handheld with L and R
buttons and a 3:2 screen, made for Game Boy Advance games). This page is the reference for making your own.

## Choosing a skin

A game uses the most specific skin chosen for it:

1. **The game's own:** tap **•••** next to it in the library, or **Skin** in the pause menu.
   **Follow settings** clears it.
2. **Its console's:** **Settings > Skins > Game Boy games**, **Game Boy Color games** or **Game Boy Advance games**
   (the console in the library). Game Boy Advance games use **AcidBoy Advance** until another skin is chosen for
   them, unless a skin for all games was chosen before that setting existed.
3. **All games:** **Settings > Skins > All games**.
4. **AcidBoy**, the app's own look.

A deleted skin falls through to the next choice. Any skin works with any game: a skin's `l` and `r` buttons are left
out on Game Boy games, and a Game Boy Advance game on a skin without them has no touch L and R. Two games on one phone both use the first game's skin, in its
portrait layout, with the top half turned round as usual.

## Importing

**Settings > Skins > Import skin…** takes a `.zip`. AcidBoy checks the whole pack first and shows what's wrong if
it can't use it; nothing is installed then. Importing a skin whose `id` is already installed replaces it, which is
how you update one. **Delete** removes an imported skin; the built-in ones stay.

Limits: at most 256 files and 20 MB unpacked, pictures at most 4096 pixels on a side. `skin.json` can be at the top
of the zip or in one folder (zipping a skin's folder does that).

## The pack

```
my-skin.zip
├── skin.json
├── portrait.png
├── landscape.png
├── dpad.png
├── button.png
└── button-down.png
```

```json
{
  "format": 2,
  "id": "me.example.mint",
  "name": "Mint",
  "author": "Me",
  "colors": { "background": "#9FD8C0", "accent": "#A01E50", "onAccent": "#FFFFFF" },
  "portrait": {
    "size": [1080, 2160],
    "align": "bottom",
    "background": "portrait.png",
    "screen": [165, 205, 750, 675],
    "elements": [
      { "type": "dpad", "rect": [100, 1250, 380, 380], "image": "dpad.png" },
      { "type": "button", "input": "a", "rect": [810, 1270, 190, 190], "image": "button.png", "pressedImage": "button-down.png", "extend": [25, 25, 25, 25] },
      { "type": "button", "input": "b", "rect": [590, 1380, 190, 190], "image": "button.png", "pressedImage": "button-down.png", "extend": [25, 25, 25, 25] },
      { "type": "button", "input": "select", "rect": [330, 1800, 170, 56] },
      { "type": "button", "input": "start", "rect": [580, 1800, 170, 56] },
      { "type": "button", "input": "l", "rect": [40, 1130, 200, 70] },
      { "type": "button", "input": "r", "rect": [840, 1130, 200, 70] },
      { "type": "pause", "rect": [960, 30, 90, 90] },
      { "type": "fastForward", "rect": [850, 30, 90, 90] }
    ]
  },
  "landscape": { "size": [2160, 1080], "screen": [650, 100, 860, 774], "elements": [ ... ] }
}
```

### Top level

| Field | | |
|---|---|---|
| `format` | optional | The pack format, `1` or `2`; `1` if missing. Format 2 adds the `l` and `r` inputs, and a pack that uses them must say `"format": 2`. A newer format is refused with a message to update AcidBoy, so older versions refuse a format-2 pack rather than misread it. Use `1` (or leave it out) for a skin without L and R, so older versions can still import it. |
| `id` | required | 1 to 64 lowercase letters, digits, `.`, `-` or `_`, starting with a letter or digit. It identifies the skin, so keep it when you update one. `default`, `classic`, `berry` and `advance` are taken. |
| `name` | optional | The name to show; the `id` if missing. |
| `author` | optional | Shown under the name in **Settings > Skins**. |
| `colors` | optional | See [Colors](#colors). |
| `portrait`, `landscape` | one required | A [layout](#layouts). A skin with only one uses it in both orientations, centered, with the background color around it. |

Unknown fields are ignored, and JSON comments and trailing commas are allowed.

### Layouts

A layout has its own coordinates: `size` is its width and height, and every rectangle is `[x, y, width, height]`
in those units. Make `size` the size of the background picture. On the phone the layout is scaled to fit,
keeping its shape. It is centered across, and the screen's spare height goes above or below it as `align` says.
The rest of the screen shows the `background` color.
Phones are mostly about 9:19.5; 1080 x 2160 for portrait and 2160 x 1080 for landscape fit most of them well.

| Field | | |
|---|---|---|
| `size` | required | `[width, height]`. |
| `screen` | required | Where the game's picture goes. The picture keeps its shape (160 x 144, 256 x 224 with a Super Game Boy border, or 240 x 160 for Game Boy Advance games) and is centered in it. AcidBoy Advance's 3:2 screen fits 240 x 160 exactly. |
| `integerScale` | optional | `true` (the default) scales the picture in whole steps once it is at least twice its size, so every pixel is the same size; `false` fills the area. |
| `align` | optional | `top`, `center` or `bottom`: where the layout sits when the screen is taller than it. Portrait layouts default to `bottom` (the buttons stay near the thumbs), landscape layouts to `center`. |
| `background` | optional | A picture drawn over the whole layout, under everything else: the body, the frame around the screen, labels. |
| `elements` | required for `pause` | The controls, drawn in order. |

The game's picture is drawn over the background, so the background doesn't need a hole for it. With
`integerScale` the picture can be a little smaller than `screen`, so make the frame's inside a dark color.

### Elements

| Field | | |
|---|---|---|
| `type` | required | `dpad`, `button`, `pause` or `fastForward`. A layout has one `pause` (required), and at most one `dpad` and one `fastForward`. |
| `rect` | required | Where it is drawn. |
| `input` | buttons | `a`, `b`, `select`, `start`, `ab` for an area that presses A and B together, or `l` and `r` (format 2) for the Game Boy Advance's shoulder buttons. `l` and `r` elements are shown only on games that have those buttons. |
| `shape` | optional | `circle`, `rect` or `pill`: the touch shape, and the drawn shape when there is no picture. Select and Start default to `pill`, L and R to `rect`, the rest to `circle`. |
| `image` | optional | The control's picture, stretched to `rect`. |
| `pressedImage` | optional | Shown instead while the control is pressed. With an `image` but no `pressedImage`, the picture is tinted with the accent color. |
| `pressed` | `dpad` only | Pictures for pressed directions, `{ "up": ..., "down": ..., "left": ..., "right": ... }`, each the size of the whole D-pad and drawn over it (usually just the darker arm on a transparent background). A direction without one gets an accent tint over that arm. |
| `label` | optional | The text on a control drawn without a picture: `"A"`, `"START"`, or `""` for none. Defaults to the button's name. |
| `extend` | optional | `[left, top, right, bottom]`, extra room around `rect` that still counts as a touch, in layout units. Thumbs are less precise than the eye, so 20 to 30 units around buttons helps. |

A control without an `image` is drawn like the app's own controls, in the skin's colors. You can mix: a body
picture with drawn buttons is a quick way to make a skin.

How touches work: several controls can be held at once. The D-pad counts touches up to 1.45 times its radius
from its center (or its `extend`, if larger), and a touch between two arms presses both. A touch inside two buttons'
areas goes to the nearer one, except L and R, which win over the D-pad's reach and the other buttons. Without an `ab` area, a touch right between A and B presses both, as in the app's own look.
When the player chooses **Directions: Joystick**, the D-pad's place shows a joystick drawn in the skin's colors
instead of its pictures.

### Colors

`#RGB`, `#RRGGBB` or `#AARRGGBB`. Any color left out keeps the app's own (which follows the phone's light or dark mode).

| Field | Used for |
|---|---|
| `background` | Around the layout, where the screen's shape differs from it. |
| `fill` | Controls drawn without a picture, and the joystick. |
| `edge` | Their outlines, and the D-pad and joystick arrows. |
| `ink` | Their labels. |
| `accent` | Pressed controls, the tint over pressed pictures, fast-forward kept on, and the outline around the game being heard on a split screen. |
| `onAccent` | Labels on pressed controls. |

## Making one

1. Draw a background for portrait (1080 x 2160) and landscape (2160 x 1080): the body, the frame around the
   screen, labels for the buttons. Give the screen the shape of the games you make it for: 10:9 for the Game Boy,
   3:2 for the Game Boy Advance.
2. Note each control's rectangle in the picture, and the screen's.
3. Write `skin.json`, zip it with the pictures, and import it. Rotate the phone to check both layouts.

The built-in Classic, Berry and AcidBoy Advance skins are made by `tools/make_builtin_skins.py` (Python with Pillow)
into `src/AcidBoy.Mobile/Resources/Raw/Skins/`. They are complete examples: copy one's folder, change its `id`, and
zip it. `advance` is the format-2 one, with L and R pictures and pressed versions.

## How it works

- `AcidBoy.Client/Skins` reads packs without any platform code, and the tests cover it:
  - `SkinParser` reads `skin.json` by hand, not through serialization, so it works in trimmed builds and names the field that is wrong.
  - `SkinPack` unzips a pack safely: it refuses paths outside the pack and counts bytes as it reads them.
  - `SkinStore` installs packs under the app's data folder in `skins/<id>/`.
  - `SkinPlacement` fits a layout into the screen.
  - `SkinChoice` picks a game's skin.
- The game entry in `library.json` keeps a game's own skin (`Skin`). The console and global choices are settings.
- In the app, `SkinManager` lists and loads skins: built-in ones from the app package, imported ones from the store.
  `LoadedSkin` decodes the pictures once. `TouchControls` places the controls, hit-tests touches and draws them. It
  does this the same way for its own look and for a skin.
