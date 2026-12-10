// Ready colours for the dressing room's makeup and skin rows (lane MAKEUP). Free for everyone; the any-colour wheel
// (Prime only) is the room's business, these are only the presets. Each list's colours go straight into the setters on
// the object createLook returns (stage/look.js): setSkinTone, setNails, setLips, setBlush, setEyeshadow.
// A hex of null means "as made" (her own painted texture); only SKIN_PRESETS carries that row, first.
//
// Skin hexes are skin ALBEDO (the colour of the skin itself, before light), in sRGB: the shader keeps her texture's
// light and dark detail, flush and subsurface warmth around that colour, so the rendered skin reads a little darker
// and warmer than the swatch under the stage's warm key.

export const SKIN_PRESETS = [
  { id: 'as-made', label: 'As made', hex: null },
  { id: 'porcelain', label: 'Porcelain', hex: '#ecd4c8' },
  { id: 'fair', label: 'Fair', hex: '#dfbca6' },
  { id: 'light', label: 'Light', hex: '#cfa585' },
  { id: 'olive', label: 'Olive', hex: '#b08a68' },
  { id: 'tan', label: 'Tan', hex: '#9a7050' },
  { id: 'brown', label: 'Brown', hex: '#75503a' },
  { id: 'deep', label: 'Deep brown', hex: '#4e3326' },
];

export const NAIL_PRESETS = [
  { id: 'candy', label: 'Candy pink', hex: '#ff6fae' },
  { id: 'ballet', label: 'Ballet pink', hex: '#f4c2cf' },
  { id: 'cherry', label: 'Cherry', hex: '#c8102e' },
  { id: 'berry', label: 'Berry', hex: '#8e1f5c' },
  { id: 'lilac', label: 'Lilac', hex: '#b79ce8' },
  { id: 'baby-blue', label: 'Baby blue', hex: '#9fd3f5' },
  { id: 'black', label: 'Black', hex: '#1d1a20' },
  { id: 'white', label: 'White', hex: '#f6f2f0' },
];

export const LIP_PRESETS = [
  { id: 'nude', label: 'Nude', hex: '#b97f76' },
  { id: 'rose', label: 'Rose', hex: '#d0607a' },
  { id: 'bubblegum', label: 'Bubblegum', hex: '#f0609e' },
  { id: 'red', label: 'Red', hex: '#b3132f' },
  { id: 'berry', label: 'Berry', hex: '#8a1f4a' },
  { id: 'coral', label: 'Coral', hex: '#f06a5a' },
  { id: 'plum', label: 'Plum', hex: '#5e2140' },
];

export const BLUSH_PRESETS = [
  { id: 'petal', label: 'Petal', hex: '#f4a0b4' },
  { id: 'peach', label: 'Peach', hex: '#f6a482' },
  { id: 'rose', label: 'Rose', hex: '#e2718c' },
  { id: 'berry', label: 'Berry', hex: '#c0507a' },
  { id: 'coral', label: 'Coral', hex: '#f07c6c' },
];

export const SHADOW_PRESETS = [
  { id: 'champagne', label: 'Champagne', hex: '#e8c9a8' },
  { id: 'rose-gold', label: 'Rose gold', hex: '#d29490' },
  { id: 'pink', label: 'Pink', hex: '#ec8cc0' },
  { id: 'lilac', label: 'Lilac', hex: '#a98ad6' },
  { id: 'smoky', label: 'Smoky', hex: '#463840' },
  { id: 'bronze', label: 'Bronze', hex: '#9c6a42' },
  { id: 'sky', label: 'Sky', hex: '#86b8e6' },
];
