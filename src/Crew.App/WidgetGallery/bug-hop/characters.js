// Bug Hop's six hoppers: their drawings (from the design), colours and perks. Loaded by index.html
// (window.BugHopCharacters) and by the node tests (module.exports).
(function (root, make) {
  if (typeof module === "object" && module.exports) module.exports = make();
  else root.BugHopCharacters = make();
})(typeof self !== "undefined" ? self : this, function () {
  // Each drawing is on a 160×140 grid. The design's own shadow ellipse is left out: the game draws one that shrinks
  // while the hopper is in the air. `foot` is where its feet touch the ground on that grid; `eyes` (and `eyeTransform`)
  // are where the X eyes go when it's squashed, drawn over the eye in the `skin` colour around it.
  const LIST = [
    {
      id: "ducky", name: "Ducky", color: "#FFD23F", confetti: ["#FFD23F", "#F2B71C", "#FF8A65"],
      perk: "Floaty", perkLine: "Floaty · longer jumps", foot: 130, skin: "#FFD23F", eyes: [[106, 50, 5.5]],
      body: `<circle cx="32" cy="86" r="13" fill="#FFD23F"/><ellipse cx="78" cy="98" rx="50" ry="32" fill="#FFD23F"/>
  <ellipse cx="70" cy="98" rx="20" ry="13" fill="#F2B71C"/><circle cx="98" cy="56" r="28" fill="#FFD23F"/>
  <ellipse cx="128" cy="62" rx="14" ry="8" fill="#FF8A65"/>
  <circle cx="106" cy="50" r="5.5" fill="#1A1A1A"/><circle cx="108" cy="48" r="1.8" fill="#FFFFFF"/>
  <circle cx="112" cy="64" r="5" fill="#FF8A65" opacity="0.45"/><ellipse cx="88" cy="40" rx="8" ry="4" fill="#FFFFFF" opacity="0.35"/>
  <path d="M74 46a26 26 0 0148-6" fill="none" stroke="#3A3C3C" stroke-width="6"/><rect x="66" y="44" width="14" height="22" rx="7" fill="#3A3C3C"/>`,
    },
    {
      id: "java", name: "Java", color: "#E2531C", confetti: ["#E2531C", "#6B3A1E", "#FFB38A"],
      perk: "Caffeinated", perkLine: "Caffeinated · starts with a shield", foot: 133, skin: "#E2531C", eyes: [[57, 78, 6], [85, 78, 6]],
      body: `<path d="M56 10c-6 7 6 11 0 18M72 6c-6 7 6 11 0 18M88 10c-6 7 6 11 0 18" fill="none" stroke="#5E6463" stroke-width="5"/>
  <path d="M110 62h4a16 16 0 010 32h-4" fill="none" stroke="#E2531C" stroke-width="12"/>
  <rect x="30" y="36" width="82" height="88" rx="28" fill="#E2531C"/><ellipse cx="71" cy="42" rx="34" ry="8" fill="#6B3A1E"/>
  <circle cx="57" cy="78" r="6" fill="#1A1A1A"/><circle cx="59" cy="76" r="2" fill="#FFFFFF"/>
  <circle cx="85" cy="78" r="6" fill="#1A1A1A"/><circle cx="87" cy="76" r="2" fill="#FFFFFF"/>
  <path d="M63 94c5 5 11 5 16 0" fill="none" stroke="#1A1A1A" stroke-width="4"/>
  <circle cx="46" cy="92" r="5" fill="#FFB38A" opacity="0.5"/><circle cx="96" cy="92" r="5" fill="#FFB38A" opacity="0.5"/>
  <ellipse cx="52" cy="127" rx="12" ry="6" fill="#3A3C3C"/><ellipse cx="90" cy="127" rx="12" ry="6" fill="#3A3C3C"/>`,
    },
    {
      id: "python", name: "Python", color: "#4B8BBE", confetti: ["#4B8BBE", "#FFD43B", "#3E7BB0"],
      perk: "Slither", perkLine: "Slither · ducks twice as fast", foot: 132, skin: "#4B8BBE", eyes: [[95, 48, 4.5], [113, 48, 4.5]],
      body: `<ellipse cx="80" cy="116" rx="50" ry="16" fill="#3E7BB0"/>
  <path d="M44 117q36 10 72 0" fill="none" stroke="#FFD43B" stroke-width="5"/>
  <ellipse cx="76" cy="99" rx="38" ry="13" fill="#4B8BBE"/>
  <path d="M50 100q26 8 52 0" fill="none" stroke="#FFD43B" stroke-width="5"/>
  <path d="M98 96C112 86 114 74 106 62" fill="none" stroke="#4B8BBE" stroke-width="24"/>
  <ellipse cx="104" cy="50" rx="25" ry="21" fill="#4B8BBE"/>
  <ellipse cx="96" cy="36" rx="8" ry="3.5" fill="#FFFFFF" opacity="0.3"/>
  <circle cx="95" cy="48" r="4.5" fill="#1A1A1A"/><circle cx="113" cy="48" r="4.5" fill="#1A1A1A"/>
  <circle cx="96.5" cy="46.5" r="1.5" fill="#FFFFFF"/><circle cx="114.5" cy="46.5" r="1.5" fill="#FFFFFF"/>
  <circle cx="95" cy="48" r="8.5" fill="none" stroke="#1A1A1A" stroke-width="2.5"/><circle cx="113" cy="48" r="8.5" fill="none" stroke="#1A1A1A" stroke-width="2.5"/>
  <path d="M103.5 48h1" stroke="#1A1A1A" stroke-width="2.5"/>
  <path d="M99 60c3 2 7 2 10 0" fill="none" stroke="#1A1A1A" stroke-width="3"/>
  <circle cx="86" cy="58" r="4" fill="#FA99A4" opacity="0.45"/><circle cx="122" cy="58" r="4" fill="#FA99A4" opacity="0.45"/>
  <path d="M104 70v7M104 77l-4 4M104 77l4 4" fill="none" stroke="#FA6B8A" stroke-width="3"/>`,
    },
    {
      id: "dev", name: "Dev", color: "#7C5CC4", confetti: ["#7C5CC4", "#F2C9A0", "#C7CCCB"],
      perk: "Full-stack", perkLine: "Full-stack · 4 lives", foot: 134, skin: "#F2C9A0", eyes: [[71, 60, 3.8], [89, 60, 3.8]],
      body: `<rect x="40" y="70" width="80" height="58" rx="28" fill="#7C5CC4"/><circle cx="80" cy="52" r="36" fill="#6A4BB0"/>
  <circle cx="80" cy="56" r="26" fill="#F2C9A0"/><path d="M56 50c4-16 44-16 48 0c-14-6-34-6-48 0z" fill="#3A2A22"/>
  <circle cx="71" cy="60" r="3.8" fill="#1A1A1A"/><circle cx="89" cy="60" r="3.8" fill="#1A1A1A"/>
  <path d="M74 70c4 3 8 3 12 0" fill="none" stroke="#1A1A1A" stroke-width="3"/>
  <circle cx="64" cy="68" r="4" fill="#FA99A4" opacity="0.45"/><circle cx="96" cy="68" r="4" fill="#FA99A4" opacity="0.45"/>
  <path d="M46 54a34 34 0 0168 0" fill="none" stroke="#2E3030" stroke-width="7"/>
  <rect x="38" y="46" width="13" height="22" rx="6.5" fill="#2E3030"/><rect x="109" y="46" width="13" height="22" rx="6.5" fill="#2E3030"/>
  <rect x="56" y="92" width="48" height="30" rx="7" fill="#C7CCCB"/><circle cx="80" cy="107" r="4" fill="#E2531C"/>
  <ellipse cx="60" cy="129" rx="12" ry="5" fill="#3A3C3C"/><ellipse cx="100" cy="129" rx="12" ry="5" fill="#3A3C3C"/>`,
    },
    {
      id: "pointer", name: "Pointer", color: "#F2F2F2", confetti: ["#F2F2F2", "#FA99A4", "#8E9493"],
      perk: "Double-click", perkLine: "Double-click · one double jump", foot: 134, skin: "#F2F2F2", eyes: [[66, 58, 5], [80, 66, 5]],
      body: `<path d="M60 120l-4 8M96 122l4 7" stroke="#8E9493" stroke-width="7"/>
  <path d="M54 20L54 100L74 84L88 112L100 106L86 78L112 76Z" fill="#F2F2F2" stroke="#F2F2F2" stroke-width="18"/>
  <circle cx="66" cy="58" r="5" fill="#1A1A1A"/><circle cx="80" cy="66" r="5" fill="#1A1A1A"/>
  <circle cx="67.5" cy="56.5" r="1.6" fill="#FFFFFF"/><circle cx="81.5" cy="64.5" r="1.6" fill="#FFFFFF"/>
  <path d="M68 76c4 3 8 3 11 1" fill="none" stroke="#1A1A1A" stroke-width="3.5"/>
  <circle cx="60" cy="72" r="4.5" fill="#FA99A4" opacity="0.5"/>
  <ellipse cx="56" cy="128" rx="10" ry="5" fill="#3A3C3C"/><ellipse cx="102" cy="129" rx="10" ry="5" fill="#3A3C3C"/>`,
    },
    {
      id: "patch", name: "Patch", color: "#F2C9A0", confetti: ["#F2C9A0", "#E8B48A", "#D69A6E"],
      perk: "Hotfix", perkLine: "Hotfix · restores lives", foot: 133, skin: "#E8B48A", eyes: [[70, 74, 5], [90, 74, 5]], eyeTransform: "rotate(-12 80 78)",
      body: `<path d="M62 104l-4 22M100 100l4 24" stroke="#C99A72" stroke-width="7"/>
  <g transform="rotate(-12 80 78)">
  <rect x="18" y="50" width="124" height="56" rx="28" fill="#F2C9A0"/><rect x="54" y="54" width="52" height="48" rx="14" fill="#E8B48A"/>
  <circle cx="30" cy="70" r="2.5" fill="#D69A6E"/><circle cx="38" cy="82" r="2.5" fill="#D69A6E"/><circle cx="30" cy="90" r="2.5" fill="#D69A6E"/>
  <circle cx="130" cy="70" r="2.5" fill="#D69A6E"/><circle cx="122" cy="82" r="2.5" fill="#D69A6E"/><circle cx="130" cy="90" r="2.5" fill="#D69A6E"/>
  <circle cx="70" cy="74" r="5" fill="#1A1A1A"/><circle cx="90" cy="74" r="5" fill="#1A1A1A"/>
  <circle cx="71.5" cy="72.5" r="1.6" fill="#FFFFFF"/><circle cx="91.5" cy="72.5" r="1.6" fill="#FFFFFF"/>
  <path d="M74 86c4 3 8 3 12 0" fill="none" stroke="#1A1A1A" stroke-width="3.5"/>
  </g>
  <ellipse cx="56" cy="128" rx="11" ry="5" fill="#3A3C3C"/><ellipse cx="106" cy="128" rx="11" ry="5" fill="#3A3C3C"/>`,
    },
  ];
  const ORDER = LIST.map(c => c.id);
  const byId = id => LIST.find(c => c.id === id) || null;

  /** X eyes over the hopper's own: a patch of its skin over each eye, then a dark X. */
  function xEyes(c) {
    const marks = c.eyes.map(([x, y, r]) => {
      const a = r * 1.05 + 1;
      return `<circle cx="${x}" cy="${y}" r="${r + 2.2}" fill="${c.skin}"/>`
        + `<path d="M${x - a} ${y - a}L${x + a} ${y + a}M${x + a} ${y - a}L${x - a} ${y + a}" stroke="#1A1A1A" stroke-width="3.2" fill="none"/>`;
    }).join("");
    return c.eyeTransform ? `<g transform="${c.eyeTransform}">${marks}</g>` : marks;
  }

  /**
   * The hopper as an SVG document. dizzy: the squashed face with X eyes (game over). scale: how many times the
   * 160×140 grid it's drawn at, so it stays sharp when a canvas scales it down.
   */
  function svg(id, options) {
    const c = byId(id);
    if (!c) throw new Error("no hopper called " + id);
    const o = options || {}, k = o.scale || 1;
    return `<svg xmlns="http://www.w3.org/2000/svg" width="${160 * k}" height="${140 * k}" viewBox="0 0 160 140" stroke-linecap="round" stroke-linejoin="round">`
      + c.body + (o.dizzy ? xEyes(c) : "") + `</svg>`;
  }

  /** The SVG as a data: URL, for an <img> or a canvas. */
  const url = (id, options) => "data:image/svg+xml;charset=utf-8," + encodeURIComponent(svg(id, options));

  /** The pick to use: the remembered one if it's still a hopper, else Ducky. */
  const pick = remembered => (byId(remembered) ? remembered : "ducky");

  /** The next or previous hopper (wrapping round). */
  function cycle(id, by) {
    const i = ORDER.indexOf(pick(id));
    return ORDER[(i + by + ORDER.length * 10) % ORDER.length];
  }

  return { LIST, ORDER, byId, svg, url, pick, cycle };
});
