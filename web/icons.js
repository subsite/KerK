'use strict';

// Vessel type icons: our own simple drawings of the craft types the game knows,
// all in one stainless-steel tone with dark cut-outs for windows. Every icon is
// drawn on a 48 x 48 grid and shares the two gradients below, which are put in
// the page once.
const VesselIcons = (() => {
  const EDGE = 'stroke="#141a21" stroke-width="1" stroke-linejoin="round"';
  const FLAT = `fill="url(#vi-steel)" ${EDGE}`; // a plate facing the light
  const ROUND = `fill="url(#vi-cyl)" ${EDGE}`;  // a rounded hull
  const HOLE = 'fill="#10151b"';

  const DEFS = '<svg width="0" height="0" style="position:absolute" aria-hidden="true"><defs>' +
    '<linearGradient id="vi-steel" x1="0" x2="0" y1="0" y2="1">' +
    '<stop offset="0" stop-color="#f2f4f6"/><stop offset="0.500" stop-color="#b3bac2"/>' +
    '<stop offset="1" stop-color="#737c86"/></linearGradient>' +
    '<linearGradient id="vi-cyl" x1="0" x2="1" y1="0" y2="0">' +
    '<stop offset="0" stop-color="#7f8892"/><stop offset="0.300" stop-color="#f4f6f8"/>' +
    '<stop offset="0.600" stop-color="#b3bac2"/><stop offset="1" stop-color="#666f79"/>' +
    '</linearGradient>' +
    '</defs></svg>';

  // A strut or leg: a steel line with a dark rim.
  function rod(d, width = 1.2) {
    return `<path d="${d}" fill="none" stroke="#141a21" stroke-width="${width + 1.6}" ` +
      `stroke-linecap="round"/><path d="${d}" fill="none" stroke="#c3c9d0" ` +
      `stroke-width="${width}" stroke-linecap="round"/>`;
  }

  const ICONS = {
    // A crew capsule on its heat shield.
    Ship:
      `<path d="M19 7h10l11 27H8z" ${ROUND}/>` +
      `<rect x="18" y="4" width="12" height="4" rx="1.200" ${FLAT}/>` +
      `<path d="M6 34h36l-3 7H9z" ${FLAT}/>` +
      `<ellipse cx="24" cy="20.500" rx="3.400" ry="5" ${HOLE}/>`,

    // A long strip of solar panels with a small body, a dish and a boom.
    Probe:
      '<g transform="rotate(-40 24 24)">' +
      rod('M24 14V5M24 34v8', 1) +
      `<rect x="1" y="20" width="18" height="8" ${FLAT}/>` +
      `<rect x="29" y="20" width="18" height="8" ${FLAT}/>` +
      `<rect x="19" y="17" width="10" height="14" rx="1.500" ${ROUND}/>` +
      `<path d="M18 13.500q6-6 12 0z" ${FLAT}/>` +
      '</g>',

    // The same strip, with a dish that is sending.
    Relay:
      '<g transform="rotate(-40 21 27)">' +
      `<rect x="-1" y="23" width="16" height="8" ${FLAT}/>` +
      `<rect x="27" y="23" width="16" height="8" ${FLAT}/>` +
      `<rect x="15" y="20.500" width="12" height="13" rx="1.500" ${ROUND}/>` +
      `<path d="M14 17q7-7.500 14 0z" ${FLAT}/>` +
      '</g>' +
      rod('M29 14a7 7 0 0 1 6 6', 1.6) +
      rod('M31 8.500a12.500 12.500 0 0 1 9.500 9.500', 1.6) +
      rod('M33 3a18 18 0 0 1 13 13', 1.6),

    // A small core between two pairs of long solar arrays.
    Station:
      '<g transform="translate(24 24) rotate(-35) scale(0.740) translate(-24 -24)">' +
      rod('M10 24h28', 1.6) +
      `<rect x="1" y="0" width="9" height="21" ${FLAT}/>` +
      `<rect x="1" y="27" width="9" height="21" ${FLAT}/>` +
      `<rect x="38" y="0" width="9" height="21" ${FLAT}/>` +
      `<rect x="38" y="27" width="9" height="21" ${FLAT}/>` +
      `<rect x="17" y="18" width="14" height="12" rx="2.500" ${ROUND}/>` +
      `<rect x="21" y="13" width="6" height="5" ${FLAT}/>` +
      `<rect x="21" y="30" width="6" height="5" ${FLAT}/>` +
      '</g>',

    // A cabin on a descent stage with splayed legs.
    Lander:
      rod('M15 31 7 42M33 31l8 11M20 31l-3 11M28 31l3 11') +
      rod('M4 42.500h6M38 42.500h6', 1.4) +
      `<path d="M21 33h6l2 5h-10z" ${FLAT}/>` +
      `<rect x="11" y="23" width="26" height="10" rx="1.500" ${FLAT}/>` +
      `<path d="M17 8h14l5 7v8H12v-8z" ${ROUND}/>` +
      `<path d="M19.500 12.500h9l2 5.500h-13z" ${HOLE}/>`,

    // A flat body on three wheels a side, with a camera mast.
    Rover:
      rod('M30 21V7M22 15h16', 1.2) +
      `<rect x="26" y="4" width="8" height="4.500" rx="1" ${FLAT}/>` +
      rod('M11 31 9 37M24 31v6M37 31l2 6') +
      `<rect x="5" y="21" width="38" height="10" rx="2.500" ${FLAT}/>` +
      [9, 24, 39].map((x) =>
        `<circle cx="${x}" cy="38.500" r="5.500" ${FLAT}/>` +
        `<circle cx="${x}" cy="38.500" r="1.800" ${HOLE}/>`).join(''),

    // A habitat module lying on short legs, with tanks on its roof.
    Base:
      rod('M11 33v7M24 33v7M37 33v7M8 40.500h6M21 40.500h6M34 40.500h6', 1.3) +
      `<rect x="9" y="10" width="9" height="8" rx="3" ${FLAT}/>` +
      `<rect x="21" y="10" width="9" height="8" rx="3" ${FLAT}/>` +
      `<rect x="38" y="19" width="7" height="12" rx="3" ${FLAT}/>` +
      `<rect x="3" y="16" width="38" height="18" rx="4" ${FLAT}/>` +
      [10, 18, 26].map((x) => `<circle cx="${x}" cy="25" r="2.600" ${HOLE}/>`).join(''),

    // A jet seen from above, climbing to the upper right.
    Plane:
      '<g transform="rotate(42 24 24)">' +
      `<path d="M24 20 4 31v4l20-5 20 5v-4z" ${FLAT}/>` +
      `<path d="M24 37l-8 5v3l8-2 8 2v-3z" ${FLAT}/>` +
      `<path d="M24 2c3 3 4 8 4 13v22c0 4-2 7-4 8-2-1-4-4-4-8V15c0-5 1-10 4-13z" ${ROUND}/>` +
      '</g>',

    // A spent tank, tumbling.
    Debris:
      '<g transform="rotate(42 24 24)">' +
      `<rect x="15" y="3" width="18" height="42" rx="2" ${ROUND}/>` +
      `<path d="M15.500 10h17M15.500 38h17" stroke="#141a21" stroke-width="1.600"/>` +
      [17, 22, 27].map((y) => `<circle cx="28" cy="${y}" r="1.900" ${HOLE}/>`).join('') +
      `<circle cx="21" cy="32" r="1.900" ${HOLE}/>` +
      '</g>',
  };
  // Types of the game without a drawing of their own.
  const SAME_AS = { EVA: 'Ship', SpaceObject: 'Debris', Unknown: 'Debris', DroppedPart: 'Debris' };

  let installed = false;
  return {
    /** The icon of a vessel type (the game's name for it) as SVG markup. */
    html(type) {
      if (!installed) {
        document.body.insertAdjacentHTML('beforeend', DEFS);
        installed = true;
      }
      const drawing = ICONS[type] || ICONS[SAME_AS[type]] || ICONS.Ship;
      return '<svg class="vessel-icon" viewBox="0 0 48 48" aria-hidden="true">' + drawing + '</svg>';
    },
    types: Object.keys(ICONS),
  };
})();
