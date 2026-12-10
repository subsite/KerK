'use strict';

// ------------------------------------------------------------------ connection

const pending = new Map();
let socket = null;
let nextId = 1;
let last = null; // latest telemetry message
const connectHooks = []; // called each time the connection is (re)established

function connect() {
  const proto = location.protocol === 'https:' ? 'wss://' : 'ws://';
  socket = new WebSocket(proto + location.host + '/ws');
  socket.onopen = () => {
    setConnected(true);
    for (const hook of connectHooks) hook();
  };
  socket.onclose = () => {
    setConnected(false);
    for (const p of pending.values()) p.reject(new Error('Disconnected'));
    pending.clear();
    setTimeout(connect, 1500);
  };
  socket.onmessage = (ev) => {
    const msg = JSON.parse(ev.data);
    if (msg.type === 'telemetry') {
      last = msg;
      render(msg);
    } else if (msg.type === 'reply') {
      const p = pending.get(msg.id);
      if (!p) return;
      pending.delete(msg.id);
      if (msg.ok) p.resolve(msg.result);
      else p.reject(new Error(msg.error));
    }
  };
}

/** Sends a command; the promise resolves with its result or rejects with the error. */
function send(cmd, args = {}) {
  return new Promise((resolve, reject) => {
    if (!socket || socket.readyState !== WebSocket.OPEN) {
      reject(new Error('Not connected'));
      return;
    }
    const id = nextId++;
    pending.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, cmd, args }));
  });
}

/** Like send, but shows a failure as a toast instead of returning it. */
function run(cmd, args) {
  return send(cmd, args).catch((e) => toast(e.message));
}

function setConnected(on) {
  const dot = $('#conn');
  dot.className = 'dot ' + (on ? 'on' : 'off');
  dot.title = on ? 'Connected' : 'Disconnected';
  if (!on) {
    showNotice('Not connected to KSP, retrying…');
    bodiesBar.update(null);
  }
}

// --------------------------------------------------------------------- helpers

function $(sel, root = document) { return root.querySelector(sel); }

function el(tag, attrs = {}, ...children) {
  const node = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs)) {
    if (k === 'class') node.className = v;
    else if (k.startsWith('on')) node.addEventListener(k.slice(2), v);
    else if (v === true) node.setAttribute(k, '');
    else if (v !== false && v != null) node.setAttribute(k, v);
  }
  for (const c of children) node.append(c);
  return node;
}

function setText(node, text) {
  if (node.textContent !== text) node.textContent = text;
}

let toastTimer = 0;
function toast(text) {
  const t = $('#toast');
  t.textContent = text;
  t.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { t.hidden = true; }, 4000);
}

/** With keepPanels, the panels that work without a vessel in flight stay up. */
function showNotice(text, keepPanels = false) {
  const n = $('#notice');
  n.hidden = !text;
  n.textContent = text || '';
  $('#panels').hidden = !!text && !keepPanels;
  $('#panels').classList.toggle('idle', !!text);
  if (text) $('#nearby').hidden = true;
}

// Settings saved under the project's first name are carried over, once.
try {
  for (const key of Object.keys(localStorage)) {
    if (!key.startsWith('kspdash.')) continue;
    const moved = 'kerk.' + key.slice(8);
    if (localStorage.getItem(moved) == null) localStorage.setItem(moved, localStorage.getItem(key));
    localStorage.removeItem(key);
  }
} catch (e) { /* the settings start empty */ }

const store = {
  get(key, def) {
    try {
      const v = localStorage.getItem('kerk.' + key);
      return v == null ? def : JSON.parse(v);
    } catch (e) { return def; }
  },
  set(key, value) {
    try { localStorage.setItem('kerk.' + key, JSON.stringify(value)); } catch (e) { /* */ }
  },
};

/** What node execution can do right now, for enabling its buttons. */
function executionState(t) {
  // Burns are flown by MechJeb when the vessel has it, by KerK itself otherwise.
  const exec = (t && t.flight && t.exec) || null;
  const executing = !!(exec && exec.executing);
  const nodes = (t && t.flight && t.nodes) ? t.nodes.length : 0;
  return { executing, nodes, canExecute: !!exec && !executing && nodes > 0 };
}

// Other mods that panels lean on, explained behind the "?" in their title bar.
// found(t) tells from telemetry whether the mod is there, or null if unknown.
// missing is what to say when it is not: a text, or a function of the telemetry.
// repo is the repository the mod lists for itself in CKAN.
const MECHJEB = {
  name: 'MechJeb 2',
  repo: 'https://github.com/MuMech/MechJeb2',
  found: (t) => (t.flight && t.mj ? !!t.mj.available : null),
  missing: (t) => (t.mj && t.mj.installed === false ? 'not installed' : 'not on this vessel'),
};
const ALARM_CLOCK = {
  name: 'Kerbal Alarm Clock',
  repo: 'https://github.com/linuxgurugamer/KerbalAlarmClock',
  found: (t) => (t.alarms ? !!t.alarms.mod : null),
  missing: 'not installed',
};

// ------------------------------------------------------------ MechJeb values

// Several panels can ask for MechJeb info items. The backend keeps one list per
// connection, so the union of all requests is sent, and sent again on reconnect.
const mjWatch = (() => {
  const requests = new Map(); // owner -> [ids]
  const sendAll = () => {
    const ids = [...new Set([...requests.values()].flat())];
    send('mj.watch', { ids }).catch(() => {});
  };
  connectHooks.push(sendAll);
  return {
    set(owner, ids) { requests.set(owner, ids); sendAll(); },
    /** The item's text as MechJeb formats it, or a dash when there is none. */
    text(t, id) {
      const v = t.mjItems && t.mjItems[id];
      return v && v.t != null ? v.t.replace(/<[^>]+>/g, '') : F.DASH;
    },
  };
})();

// ---------------------------------------------------------------------- panels

const F = Fmt;

const HIDE_ROW = Symbol('hide row');

/** A panel is { id, title, build(body), update(t) }. Readouts are a common case. */
function readoutPanel(id, title, rows, always = false) {
  const cells = [];
  return {
    id, title, always,
    build(body) {
      const dl = el('dl', { class: 'readout' });
      for (const [label] of rows) {
        const dd = el('dd');
        cells.push(dd);
        dl.append(el('dt', {}, label), dd);
      }
      body.append(dl);
    },
    update(t) {
      rows.forEach(([, fn], i) => {
        let text;
        try { text = fn(t); } catch (e) { text = F.DASH; }
        // A row whose value is HIDE_ROW is left out (label and value).
        const hide = text === HIDE_ROW;
        cells[i].hidden = hide;
        cells[i].previousSibling.hidden = hide;
        if (!hide) setText(cells[i], text == null ? F.DASH : String(text));
      });
    },
  };
}

function transitionText(o, ut) {
  if (!o || !o.transitionUt) return F.DASH;
  const what = o.transition === 'ENCOUNTER' ? 'Encounter' : 'Escape';
  return `${what}${o.nextBody ? ' → ' + o.nextBody : ''} in ${F.time(o.transitionUt - ut)}`;
}

const vesselPanel = readoutPanel('vessel', 'Vessel', [
  ['Name', (t) => t.vessel.name],
  ['Type', (t) => t.vessel.type],
  ['Situation', (t) => t.vessel.situation.replace(/_/g, ' ').toLowerCase()],
  ['Mass', (t) => F.mass(t.vessel.mass)],
  ['Parts', (t) => t.vessel.parts],
  ['Crew', (t) => t.vessel.crew],
  ['Stage', (t) => t.vessel.stage],
  ['Throttle', (t) => F.num(t.vessel.throttle * 100, 0) + ' %'],
  ['G-force', (t) => F.num(t.vessel.gForce, 2) + ' g'],
  ['SAS / RCS', (t) => (t.vessel.sas ? 'on' : 'off') + ' / ' + (t.vessel.rcs ? 'on' : 'off')],
]);

const orbitPanel = readoutPanel('orbit', 'Orbit', [
  ['Body', (t) => t.orbit.body],
  ['Apoapsis', (t) => F.dist(t.orbit.ap)],
  ['Periapsis', (t) => F.dist(t.orbit.pe)],
  ['Lowest safe altitude', (t) => F.dist(t.orbit.safeAlt)],
  ['Atmosphere', (t) => (F.ok(t.orbit.atmHeight) ? F.dist(t.orbit.atmHeight) : HIDE_ROW)],
  ['Time to Ap', (t) => F.time(t.orbit.timeToAp)],
  ['Time to Pe', (t) => F.time(t.orbit.timeToPe)],
  ['Period', (t) => F.time(t.orbit.period)],
  ['Inclination', (t) => F.angle(t.orbit.inc, 3)],
  ['Eccentricity', (t) => F.num(t.orbit.ecc, 5)],
  ['Semi-major axis', (t) => F.dist(t.orbit.sma)],
  ['LAN', (t) => F.angle(t.orbit.lan)],
  ['Arg. of Pe', (t) => F.angle(t.orbit.argPe)],
  ['True anomaly', (t) => F.angle(t.orbit.trueAnomaly)],
  ['Orbital speed', (t) => F.speed(t.orbit.speed)],
  ['Altitude', (t) => F.dist(t.orbit.altitude)],
  ['Next SOI', (t) => transitionText(t.orbit, t.ut)],
]);

const surfacePanel = readoutPanel('surface', 'Surface', [
  ['Body', (t) => t.surface.body],
  ['Altitude (sea)', (t) => F.dist(t.surface.altitude)],
  ['Altitude (terrain)', (t) => F.dist(t.surface.radarAlt)],
  ['Vertical speed', (t) => F.speed(t.surface.verticalSpeed)],
  ['Horizontal speed', (t) => F.speed(t.surface.horizontalSpeed)],
  ['Surface speed', (t) => F.speed(t.surface.speed)],
  ['Heading', (t) => F.angle(t.surface.heading, 1)],
  ['Pitch', (t) => F.angle(t.surface.pitch, 1)],
  ['Roll', (t) => F.angle(t.surface.roll, 1)],
  ['Latitude', (t) => F.latLon(t.surface.lat, 'N', 'S')],
  ['Longitude', (t) => F.latLon(t.surface.lon, 'E', 'W')],
  ['Biome', (t) => t.surface.biome || F.DASH],
  ['Gravity', (t) => F.num(t.surface.gravity, 2) + ' m/s²'],
  ['Mach', (t) => (t.surface.atmDensity > 0 ? F.num(t.surface.mach, 2) : F.DASH)],
  ['Dynamic pressure', (t) => (t.surface.atmDensity > 0 ? F.pressure(t.surface.dynPressure) : F.DASH)],
  ['Static pressure', (t) => (t.surface.atmDensity > 0 ? F.pressure(t.surface.staticPressure) : F.DASH)],
]);

// ----------------------------------------------------------------- delta-v panel

const stagesPanel = (() => {
  let tbody, total;
  return {
    id: 'stages', title: 'Delta-V',
    build(body) {
      tbody = el('tbody');
      total = el('p', { class: 'muted' });
      body.append(
        el('table', { class: 'grid' },
          el('thead', {}, el('tr', {},
            ...['Stage', 'Δv', 'Δv vac', 'TWR', 'Isp', 'Burn'].map((h) => el('th', {}, h)))),
          tbody),
        total);
    },
    update(t) {
      const s = t.stages;
      const rows = s ? s.list.filter((x) => x.dv > 0 || x.thrust > 0) : [];
      while (tbody.rows.length > rows.length) tbody.deleteRow(-1);
      while (tbody.rows.length < rows.length) {
        const tr = tbody.insertRow();
        for (let i = 0; i < 6; i++) tr.insertCell();
      }
      rows.forEach((x, i) => {
        const c = tbody.rows[i].cells;
        setText(c[0], String(x.stage));
        setText(c[1], F.num(x.dv, 0));
        setText(c[2], F.num(x.dvVac, 0));
        setText(c[3], F.num(x.twr, 2));
        setText(c[4], F.num(x.isp, 0) + ' s');
        setText(c[5], F.time(x.burnTime));
      });
      setText(total, s
        ? `Total ${F.dv(s.totalDv)} (vacuum ${F.dv(s.totalDvVac)}), burn ${F.time(s.totalBurnTime)}`
        : 'Delta-v data not available');
    },
  };
})();

// --------------------------------------------------------------- resources panel

const resourcesPanel = (() => {
  let box;
  const rows = new Map();
  return {
    id: 'resources', title: 'Resources',
    build(body) { box = el('div', { class: 'bars' }); body.append(box); },
    update(t) {
      const list = t.resources || [];
      const seen = new Set();
      for (const r of list) {
        seen.add(r.name);
        let row = rows.get(r.name);
        if (!row) {
          row = {
            fill: el('span', { class: 'fill' }),
            text: el('span', { class: 'bar-text' }),
          };
          row.root = el('div', { class: 'bar-row' },
            el('span', { class: 'bar-name' }, r.name),
            el('span', { class: 'bar' }, row.fill),
            row.text);
          rows.set(r.name, row);
          box.append(row.root);
        }
        const pct = r.max > 0 ? (100 * r.amount) / r.max : 0;
        row.fill.style.width = pct.toFixed(1) + '%';
        setText(row.text, `${F.num(r.amount, 1)} / ${F.num(r.max, 1)}`);
      }
      for (const [name, row] of rows) {
        if (!seen.has(name)) { row.root.remove(); rows.delete(name); }
      }
    },
  };
})();

// ------------------------------------------------------------------ target panel

const targetPanel = (() => {
  // Computed by MechJeb for the current orbit (maneuver nodes are not included).
  const CLOSEST_APPROACH = 'Value:InfoItems.TargetClosestApproachDistance';
  mjWatch.set('target', [CLOSEST_APPROACH]);
  const info = readoutPanel('', '', [
    ['Target', (t) => t.target.name],
    ['Distance', (t) => F.dist(t.target.distance)],
    ['Relative speed', (t) => F.speed(t.target.relSpeed)],
    ['Relative inclination', (t) => F.angle(t.target.relInc, 3)],
    ['Closest approach', (t) => mjWatch.text(t, CLOSEST_APPROACH)],
    ['Apoapsis', (t) => F.dist(t.target.ap)],
    ['Periapsis', (t) => F.dist(t.target.pe)],
    ['Inclination', (t) => F.angle(t.target.inc, 3)],
    ['Period', (t) => F.time(t.target.period)],
  ]);
  let select, infoBox, none;

  async function loadList() {
    let list;
    try { list = await send('target.list'); } catch (e) { toast(e.message); return; }
    select.replaceChildren(el('option', { value: '' }, 'Choose target…'));
    const bodies = el('optgroup', { label: 'Bodies' });
    for (const b of list.bodies) {
      bodies.append(el('option', { value: 'body:' + b.name }, b.name));
    }
    const vessels = el('optgroup', { label: 'Vessels' });
    for (const v of list.vessels) {
      vessels.append(el('option', { value: 'vessel:' + v.id },
        `${v.name} (${v.type}, ${v.body})`));
    }
    select.append(bodies);
    if (list.vessels.length) select.append(vessels);
  }

  function choose() {
    const value = select.value;
    if (!value) return;
    const i = value.indexOf(':');
    const kind = value.slice(0, i);
    const key = value.slice(i + 1);
    run('target.set', kind === 'body' ? { kind, name: key } : { kind, id: key });
    select.value = '';
  }

  return {
    id: 'target', title: 'Target',
    needs: {
      mod: MECHJEB,
      text: 'Only the closest approach comes from MechJeb. Choosing a target and ' +
        'the other values use the stock game.',
    },
    build(body) {
      select = el('select', { onfocus: loadList, onchange: choose },
        el('option', { value: '' }, 'Choose target…'));
      infoBox = el('div');
      none = el('p', { class: 'muted' }, 'No target selected');
      info.build(infoBox);
      body.append(
        el('div', { class: 'row' }, select,
          el('button', { onclick: () => run('target.clear') }, 'Clear')),
        none, infoBox);
    },
    update(t) {
      none.hidden = !!t.target;
      infoBox.hidden = !t.target;
      if (t.target) info.update(t);
    },
  };
})();

// ------------------------------------------------------------- node editor panel

const nodesPanel = (() => {
  const DV_STEPS = [0.01, 0.1, 1, 10, 100];
  const TIME_STEPS = [[1, '1 s'], [10, '10 s'], [60, '1 min'], [600, '10 min'],
    [3600, '1 h']];
  // [key, label, name of the negative direction, name of the positive direction]
  const AXES = [
    ['prograde', 'Prograde', 'Retrograde', 'Prograde'],
    ['normal', 'Normal', 'Anti-normal', 'Normal'],
    ['radial', 'Radial out', 'Radial in', 'Radial out'],
  ];

  // The navball / maneuver gizmo symbols, drawn as line art in the axis colour.
  const TICKS = (r1, r2, angles) => angles.map((deg) => {
    const a = (deg * Math.PI) / 180;
    const p = (r) => `${(12 + r * Math.cos(a)).toFixed(2)} ${(12 + r * Math.sin(a)).toFixed(2)}`;
    return `M${p(r1)} L${p(r2)}`;
  }).join(' ');
  const SYMBOLS = {
    'Prograde': `<circle cx="12" cy="12" r="5"/><path d="${TICKS(5, 10.5, [-90, 0, 180])}"/>`,
    'Retrograde': `<circle cx="12" cy="12" r="5"/>` +
      `<path d="${TICKS(5, 10.5, [-90, 30, 150])} M8.5 8.5 L15.5 15.5 M15.5 8.5 L8.5 15.5"/>`,
    'Normal': `<path d="M12 4 L20 18 L4 18 Z"/><circle cx="12" cy="13.6" r="1" fill="currentColor"/>`,
    'Anti-normal': `<path d="M4 6 L20 6 L12 20 Z ${TICKS(8, 11.5, [-90, 30, 150])}"/>` +
      `<circle cx="12" cy="10.4" r="1" fill="currentColor"/>`,
    'Radial out': `<circle cx="12" cy="12" r="4.5"/><path d="${TICKS(4.5, 10.5, [45, 135, 225, 315])}"/>` +
      `<circle cx="12" cy="12" r="1" fill="currentColor"/>`,
    'Radial in': `<circle cx="12" cy="12" r="8"/><path d="${TICKS(2.5, 8, [45, 135, 225, 315])}"/>`,
  };

  function symbolButton(name, onclick) {
    const b = el('button', { class: 'symbol', title: name, 'aria-label': name, onclick });
    b.innerHTML = `<svg viewBox="0 0 24 24" width="20" height="20" fill="none" ` +
      `stroke="currentColor" stroke-width="1.8" stroke-linecap="round" ` +
      `stroke-linejoin="round" aria-hidden="true">${SYMBOLS[name]}</svg>`;
    return b;
  }

  let selected = 0;
  let dvStep = store.get('dvStep', 1);
  let timeStep = Number(store.get('timeStep', 10)) || 10;
  let tabs, editor, empty, summary, after, orbitsLeft;
  const inputs = {};

  const node = () => (last && last.nodes ? last.nodes[selected] : null);

  function nudge(args) {
    if (node()) run('node.nudge', { index: selected, ...args });
  }

  function nudgeTime(sign) {
    const n = node();
    if (!n) return;
    nudge({ ut: sign * timeStep });
  }

  // Moves the node a whole orbit earlier or later, like MechJeb's -o / +o.
  function nudgeOrbit(sign) {
    const n = node();
    if (!n) return;
    if (!F.ok(n.patchPeriod)) { toast('This orbit has no period'); return; }
    if (sign < 0 && n.ut - n.patchPeriod <= last.ut) {
      toast('The node is less than one orbit away');
      return;
    }
    nudge({ ut: sign * n.patchPeriod });
  }

  // Removes all whole orbits, leaving the node at the same point of the orbit.
  function resetOrbits() {
    const n = node();
    if (!n || !F.ok(n.patchPeriod)) return;
    const orbits = Math.floor((n.ut - last.ut) / n.patchPeriod);
    if (orbits > 0) nudge({ ut: -orbits * n.patchPeriod });
  }

  function stepSelect(steps, current, onpick) {
    const s = el('select', { onchange: () => onpick(Number(s.value)) });
    for (const item of steps) {
      const [value, label] = Array.isArray(item) ? item : [item, item + ' m/s'];
      s.append(el('option', { value, selected: value === current }, label));
    }
    return s;
  }

  function addNode(args) {
    send('node.add', args).then((r) => { selected = r.index; }, (e) => toast(e.message));
  }

  return {
    id: 'nodes', title: 'Maneuver Node Editor',
    build(body) {
      tabs = el('div', { class: 'tabs' });
      empty = el('p', { class: 'muted' }, 'No maneuver nodes');
      editor = el('div');

      orbitsLeft = el('span', {
        class: 'orbits', title: 'Whole orbits remaining before the node',
      });
      for (const [key, label, negative, positive] of AXES) {
        const input = el('input', {
          type: 'number', step: 'any', class: 'num', title: label + ' (m/s)',
          onchange: () => {
            const value = Number(input.value);
            if (isFinite(value)) run('node.set', { index: selected, [key]: value });
          },
        });
        inputs[key] = input;
        editor.append(el('div', { class: 'row axis-row ' + key },
          el('label', { class: 'axis ' + key }, label),
          symbolButton(negative, () => nudge({ [key]: -dvStep })),
          input,
          symbolButton(positive, () => nudge({ [key]: dvStep })),
          el('button', {
            class: 'small', title: 'Set ' + label.toLowerCase() + ' to zero',
            onclick: () => run('node.set', { index: selected, [key]: 0 }),
          }, 'Reset')));
      }
      editor.append(
        el('div', { class: 'row' },
          el('label', { class: 'axis' }, 'Δv step'),
          stepSelect(DV_STEPS, dvStep, (v) => { dvStep = v; store.set('dvStep', v); }),
          el('button', {
            onclick: () => run('node.set',
              { index: selected, prograde: 0, normal: 0, radial: 0 }),
          }, 'Reset all')),
        el('div', { class: 'row' },
          el('label', { class: 'axis' }, 'Time'),
          el('button', { onclick: () => nudgeTime(-1) }, '−'),
          stepSelect(TIME_STEPS, timeStep, (v) => { timeStep = v; store.set('timeStep', v); }),
          el('button', { onclick: () => nudgeTime(1) }, '+')),
        el('div', { class: 'row' },
          el('label', { class: 'axis' }, 'Orbit'),
          el('button', { title: 'One orbit earlier', onclick: () => nudgeOrbit(-1) }, '−'),
          orbitsLeft,
          el('button', { title: 'One orbit later', onclick: () => nudgeOrbit(1) }, '+'),
          el('button', {
            title: 'Move the node to its next occurrence (0 orbits)', onclick: resetOrbits,
          }, 'Reset')),
        el('div', { class: 'row' },
          el('label', { class: 'axis' }, 'Snap to'),
          el('button', { onclick: () => run('node.snap', { index: selected, to: 'ap' }) }, 'Apoapsis'),
          el('button', { onclick: () => run('node.snap', { index: selected, to: 'pe' }) }, 'Periapsis')));

      summary = readoutPanel('', '', [
        ['Total Δv', (n) => F.dv(n.dv)],
        ['Remaining Δv', (n) => (n.index === 0 ? F.dv(n.remainingDv) : F.DASH)],
        ['Time to node', (n) => F.time(n.ut - last.ut)],
        ['Burn time', (n) => F.time(n.burnTime)],
        ['Start burn in', (n) => (F.ok(n.burnTime) ? F.time(n.ut - last.ut - n.burnTime / 2) : F.DASH)],
      ]);
      after = readoutPanel('', '', [
        ['Apoapsis', (n) => F.dist(n.after.ap)],
        ['Periapsis', (n) => F.dist(n.after.pe)],
        ['Inclination', (n) => F.angle(n.after.inc, 3)],
        ['Eccentricity', (n) => F.num(n.after.ecc, 5)],
        ['Period', (n) => F.time(n.after.period)],
        ['Next SOI', (n) => transitionText(n.after, last.ut)],
      ]);
      const summaryBox = el('div');
      const afterBox = el('div');
      summary.build(summaryBox);
      after.build(afterBox);
      editor.append(summaryBox, el('h3', {}, 'Orbit after node'), afterBox,
        el('div', { class: 'row' },
          el('button', {
            onclick: () => run('warp.toNode', { index: selected, lead: 60 }),
          }, 'Warp to node'),
          el('button', {
            class: 'danger', onclick: () => run('node.remove', { index: selected }),
          }, 'Delete node')));

      body.append(tabs, empty, editor,
        el('div', { class: 'row add' },
          el('span', { class: 'muted' }, 'Add node:'),
          el('button', { onclick: () => addNode({ at: 'time', in: 600 }) }, 'In 10 min'),
          el('button', { onclick: () => addNode({ at: 'ap' }) }, 'At Ap'),
          el('button', { onclick: () => addNode({ at: 'pe' }) }, 'At Pe')));
    },
    update(t) {
      const nodes = t.nodes || [];
      if (selected >= nodes.length) selected = Math.max(0, nodes.length - 1);
      empty.hidden = nodes.length > 0;
      editor.hidden = nodes.length === 0;

      while (tabs.children.length > nodes.length) tabs.lastChild.remove();
      while (tabs.children.length < nodes.length) {
        const i = tabs.children.length;
        tabs.append(el('button', { onclick: () => { selected = i; render(last); } },
          'Node ' + (i + 1)));
      }
      [...tabs.children].forEach((b, i) => b.classList.toggle('active', i === selected));
      tabs.hidden = nodes.length < 2;

      const n = nodes[selected];
      if (!n) return;
      for (const [key] of AXES) {
        const input = inputs[key];
        // Do not overwrite a field while the user is typing in it.
        if (document.activeElement !== input) {
          const text = n[key].toFixed(2);
          if (input.value !== text) input.value = text;
        }
      }
      const orbits = Math.floor((n.ut - t.ut) / n.patchPeriod);
      setText(orbitsLeft, F.ok(orbits) ? Math.max(0, orbits) + (orbits === 1 ? ' orbit' : ' orbits')
        : F.DASH);
      summary.update(n);
      if (n.after) after.update(n);
    },
  };
})();

// ---------------------------------------------------------------- planner panel

const plannerPanel = (() => {
  // Time choices that need an extra value.
  const NEEDS_LEAD = 'X_FROM_NOW';
  const NEEDS_ALTITUDE = 'ALTITUDE';

  let message, form, opSelect, paramBox, timeBox, appendBox, execState, autowarpBox;
  let executeOne, executeAll, abort, execWarning;
  // Operation descriptions: KerK's own, and MechJeb's when the vessel has it.
  // Both describe themselves the same way; 'source' says who makes the nodes.
  let ops = [];
  let nativeOps = null;
  let mjOps = null;
  let shownWithMj = null; // whether the list on screen includes MechJeb's
  let loading = false;
  let retryAt = 0;
  let current = null;    // { op, inputs: Map(key -> input), timeSelect, lead, altitude }

  async function fetchOps(cmd, source) {
    const list = await send(cmd);
    return list.map((o) => ({ ...o, source, value: source + ':' + o.id }));
  }

  async function load(withMj) {
    if (loading || shownWithMj === withMj || Date.now() < retryAt) return;
    loading = true;
    try {
      if (!nativeOps) nativeOps = await fetchOps('plan.operations', 'native');
      if (withMj && !mjOps) mjOps = await fetchOps('mj.operations', 'mj');
      ops = nativeOps.concat(withMj ? mjOps : []);
      const group = (label, list) => el('optgroup', { label },
        ...list.map((o) => el('option', { value: o.value }, o.name)));
      const chosen = opSelect.value || store.get('plannerOp', '');
      opSelect.replaceChildren(group('KerK', nativeOps),
        ...(withMj ? [group('MechJeb', mjOps)] : []));
      if (ops.some((o) => o.value === chosen)) opSelect.value = chosen;
      shownWithMj = withMj;
      showOperation(false);
    } catch (e) {
      retryAt = Date.now() + 5000;
      toast(e.message);
    } finally {
      loading = false;
    }
  }

  function field(label, input, unit) {
    return el('div', { class: 'row' },
      el('label', { class: 'wide' }, label), input,
      el('span', { class: 'unit' }, unit || ''));
  }

  /** Shows the chosen operation's fields; 'remember' keeps the choice for next time. */
  function showOperation(remember = true) {
    const op = ops.find((o) => o.value === opSelect.value);
    if (!op) return;
    if (current && current.op === op) return; // the list was rebuilt around it
    if (remember) store.set('plannerOp', op.value);
    current = { op, inputs: new Map() };

    paramBox.replaceChildren();
    for (const p of op.params) {
      let input;
      if (p.type === 'bool') {
        input = el('input', { type: 'checkbox', checked: !!p.value });
      } else {
        input = el('input', {
          type: 'number', class: 'num', step: p.type === 'int' ? '1' : 'any', value: p.value,
        });
      }
      current.inputs.set(p.key, input);
      paramBox.append(field(p.label, input, p.unit));
    }

    timeBox.replaceChildren();
    if (op.time && op.time.options.length) {
      const t = op.time;
      current.timeSelect = el('select', { onchange: updateTimeFields },
        ...t.options.map((o, i) => el('option', { value: i, selected: i === t.current }, o.label)));
      current.lead = el('input', { type: 'number', class: 'num', step: 'any', value: t.leadTime });
      current.altitude = el('input', { type: 'number', class: 'num', step: 'any', value: t.altitude });
      current.leadRow = field('Time from now', current.lead, 's');
      current.altitudeRow = field('Altitude', current.altitude, t.altitudeUnit);
      timeBox.append(
        el('div', { class: 'row' }, el('label', { class: 'wide' }, 'Schedule the burn'),
          current.timeSelect),
        current.leadRow, current.altitudeRow);
      updateTimeFields();
    }
  }

  function updateTimeFields() {
    const ref = current.op.time.options[Number(current.timeSelect.value)].ref;
    current.leadRow.hidden = ref !== NEEDS_LEAD;
    current.altitudeRow.hidden = ref !== NEEDS_ALTITUDE;
  }

  function plan(execute) {
    if (!current) return;
    const params = {};
    for (const p of current.op.params) {
      const input = current.inputs.get(p.key);
      if (p.type === 'bool') {
        params[p.key] = input.checked;
      } else {
        const value = Number(input.value);
        if (input.value === '' || !isFinite(value)) {
          toast(p.label + ': enter a number');
          return;
        }
        params[p.key] = value;
        p.value = value;
      }
    }
    const time = {};
    if (current.timeSelect) {
      time.ref = Number(current.timeSelect.value);
      time.leadTime = Number(current.lead.value) || 0;
      time.altitude = Number(current.altitude.value) || 0;
      current.op.time.current = time.ref;
      current.op.time.leadTime = time.leadTime;
      current.op.time.altitude = time.altitude;
    }
    send(current.op.source === 'mj' ? 'mj.plan' : 'plan.make', {
      op: current.op.id, params, time, append: appendBox.checked, execute,
    }).then((r) => { if (r && r.warning) toast(r.warning); }, (e) => toast(e.message));
  }

  return {
    id: 'planner', title: 'Maneuver Planner',
    needs: {
      mod: MECHJEB,
      text: 'Optional. KerK plans the common maneuvers itself and flies simple ' +
        'burns: the stock SAS holds the direction, and it does not stage. When ' +
        'the vessel has MechJeb (a MechJeb part, or MechJeb on every command pod ' +
        'as the MechJeb for All mod gives), the operations of its Maneuver ' +
        'Planner are added to the list and MechJeb flies the burns.',
    },
    build(body) {
      message = el('p', { class: 'muted' });
      opSelect = el('select', { onchange: () => showOperation() });
      paramBox = el('div');
      timeBox = el('div');
      appendBox = el('input', { type: 'checkbox' });
      autowarpBox = el('input', {
        type: 'checkbox',
        onchange: () => {
          store.set('autowarp', autowarpBox.checked);
          run('exec.autowarp', { on: autowarpBox.checked });
        },
      });
      // The game forgets the choice when it restarts; the panel reminds it.
      connectHooks.push(() => {
        const saved = store.get('autowarp', null);
        if (saved != null) send('exec.autowarp', { on: !!saved }).catch(() => {});
      });
      execState = el('span', { class: 'muted' });
      form = el('div', {},
        el('div', { class: 'row' }, opSelect),
        paramBox, timeBox,
        el('label', { class: 'check' }, appendBox,
          ' Plan after the last node (otherwise existing nodes are replaced)'),
        el('div', { class: 'row' },
          el('button', { class: 'primary', onclick: () => plan(false) }, 'Create node'),
          el('button', { onclick: () => plan(true) }, 'Create and execute')),
        el('h3', {}, 'Node execution'),
        el('div', { class: 'row' },
          executeOne = el('button', { onclick: () => run('exec.start', { all: false }) },
            'Execute next node'),
          executeAll = el('button', { onclick: () => run('exec.start', { all: true }) },
            'Execute all'),
          abort = el('button', { class: 'danger', onclick: () => run('exec.abort') }, 'Abort')),
        el('div', { class: 'row' },
          el('label', { class: 'check' }, autowarpBox, ' Auto-warp'), execState),
        execWarning = el('p', { class: 'exec-warning', hidden: true }));
      body.append(message, form);
    },
    update(t) {
      const state = executionState(t);
      executeOne.disabled = !state.canExecute;
      executeAll.disabled = !state.canExecute || state.nodes < 2;
      abort.disabled = !state.executing;
      const exec = t.exec;
      const available = !!(t.flight && exec);
      message.hidden = available;
      form.hidden = !available;
      if (!available) {
        setText(message, 'Maneuvers can be planned when a vessel is flown');
        return;
      }
      load(!!(t.mj && t.mj.available));
      if (document.activeElement !== autowarpBox) autowarpBox.checked = !!exec.autowarp;
      const states = {
        ALIGN: 'turning to the node', WARP: 'warping to the burn',
        WARPALIGN: 'aligning / warping', LEAD: 'waiting for burn', BURN: 'burning',
      };
      setText(execState, (exec.executing
        ? 'Executing: ' + (states[exec.state] || exec.state)
        : exec.message || 'Idle') + ' · flown by ' + exec.by);
      setText(execWarning, exec.warning || '');
      execWarning.hidden = !exec.warning;
    },
  };
})();

// ----------------------------------------------------- MechJeb readouts panel

// Any of MechJeb's info items, chosen by the user. The backend only computes the
// ones that are being watched, so the list is sent again after every reconnect.
const readoutsPanel = (() => {
  let chosen = store.get('mjItems', []); // [{ id, name }]
  let catalog = null;                    // [{ id, name, category, description }]
  let rowsBox, hint, editBox, editButton, filterInput, categorySelect, listBox;
  let editing = false;
  const cells = new Map();

  const watch = () => mjWatch.set('readouts', chosen.map((c) => c.id));
  watch();

  function save() {
    store.set('mjItems', chosen);
    watch();
    buildRows();
  }

  function buildRows() {
    cells.clear();
    const dl = el('dl', { class: 'readout' });
    for (const item of chosen) {
      const dd = el('dd');
      cells.set(item.id, dd);
      dl.append(el('dt', {}, item.name), dd);
    }
    rowsBox.replaceChildren(dl);
    hint.hidden = chosen.length > 0 || editing;
  }

  function move(id, delta) {
    const i = chosen.findIndex((c) => c.id === id);
    const j = i + delta;
    if (i < 0 || j < 0 || j >= chosen.length) return;
    [chosen[i], chosen[j]] = [chosen[j], chosen[i]];
    save();
    buildList();
  }

  function buildList() {
    if (!catalog) return;
    const text = filterInput.value.trim().toLowerCase();
    const category = categorySelect.value;
    const picked = new Set(chosen.map((c) => c.id));
    const items = category === '*chosen'
      ? chosen.map((c) => catalog.find((x) => x.id === c.id)).filter(Boolean)
      : catalog.filter((x) => !category || x.category === category);
    listBox.replaceChildren();
    for (const item of items) {
      if (text && !item.name.toLowerCase().includes(text)) continue;
      const box = el('input', { type: 'checkbox', checked: picked.has(item.id) });
      box.addEventListener('change', () => {
        if (box.checked) chosen.push({ id: item.id, name: item.name });
        else chosen = chosen.filter((c) => c.id !== item.id);
        save();
        if (category === '*chosen') buildList();
      });
      const row = el('div', { class: 'pick' },
        el('label', { title: item.description || '' }, box, ' ' + item.name),
        el('span', { class: 'muted' }, item.category));
      if (category === '*chosen') {
        row.append(
          el('button', { class: 'small', title: 'Move up', onclick: () => move(item.id, -1) }, '↑'),
          el('button', { class: 'small', title: 'Move down', onclick: () => move(item.id, 1) }, '↓'));
      }
      listBox.append(row);
    }
    if (!listBox.children.length) listBox.append(el('p', { class: 'muted' }, 'Nothing matches'));
  }

  async function toggleEdit() {
    editing = !editing;
    editBox.hidden = !editing;
    setText(editButton, editing ? 'Done' : 'Edit');
    hint.hidden = chosen.length > 0 || editing;
    if (!editing || catalog) { buildList(); return; }
    try {
      catalog = await send('mj.items');
      const categories = [...new Set(catalog.map((x) => x.category))];
      categorySelect.replaceChildren(
        el('option', { value: '' }, 'All categories'),
        el('option', { value: '*chosen' }, 'Chosen (reorder)'),
        ...categories.map((c) => el('option', { value: c }, c)));
      buildList();
    } catch (e) {
      toast(e.message);
    }
  }

  return {
    id: 'readouts', title: 'MechJeb Readouts',
    needs: {
      mod: MECHJEB,
      text: 'Optional. Every value here is one of the items MechJeb offers for its ' +
        'custom info windows, computed by MechJeb for the vessel you are flying. ' +
        'Without MechJeb this panel stays empty.',
    },
    build(body) {
      rowsBox = el('div');
      hint = el('p', { class: 'muted' }, 'Press Edit to choose which MechJeb values to show.');
      filterInput = el('input', { type: 'search', placeholder: 'Filter…', oninput: buildList });
      categorySelect = el('select', { onchange: buildList });
      listBox = el('div', { class: 'picklist' });
      editBox = el('div', { hidden: true },
        el('div', { class: 'row' }, filterInput, categorySelect), listBox);
      editButton = el('button', { class: 'small', onclick: toggleEdit }, 'Edit');
      body.append(rowsBox, hint, el('div', { class: 'row' }, editButton), editBox);
      buildRows();
    },
    update(t) {
      for (const [id, cell] of cells) {
        setText(cell, mjWatch.text(t, id));
      }
    },
  };
})();

// ---------------------------------------------------------------- delta-v map

// The numbers of the community "subway" delta-v map (v1.7.3, map design by
// /u/swashlebucky, CC BY-NC-SA 4.0), for the stock bodies. Each stop is listed
// with the stop one step closer to Kerbin's surface and the vacuum delta-v of
// that leg in m/s. 'in' / 'out' mark legs where aerobraking can replace the
// burn when travelling towards / away from Kerbin's surface along the map; the
// last number is the largest plane change the leg may need.
const DV_MAP = (() => {
  const legs = {
    'Kerbin:orbit': ['Kerbin:surface', 3400, 'in'],
    'Kerbin:escape': ['Kerbin:orbit', 930, 'in'],
    'Mun:intercept': ['Kerbin:orbit', 860, 'in'],
    'Minmus:intercept': ['Kerbin:orbit', 930, 'in', 340],
    'Moho:intercept': ['Kerbin:escape', 760, 'in', 2520],
    'Eve:intercept': ['Kerbin:escape', 90, 'in', 430],
    'Eve:capture': ['Eve:intercept', 80, 'out'],
    'Eve:orbit': ['Eve:capture', 1300, 'out'],
    'Eve:surface': ['Eve:orbit', 8000, 'out'],
    'Gilly:intercept': ['Eve:capture', 60],
    'Duna:intercept': ['Kerbin:escape', 130, 'in', 10],
    'Duna:capture': ['Duna:intercept', 250, 'out'],
    'Duna:orbit': ['Duna:capture', 360, 'out'],
    'Duna:surface': ['Duna:orbit', 1450, 'out'],
    'Ike:intercept': ['Duna:capture', 30],
    'Dres:intercept': ['Kerbin:escape', 610, 'in', 1010],
    'Jool:intercept': ['Kerbin:escape', 980, 'in', 270],
    'Jool:capture': ['Jool:intercept', 160, 'out'],
    'Jool:orbit': ['Jool:capture', 2780, 'out'],
    'Jool:surface': ['Jool:orbit', 14000, 'out'],
    'Pol:intercept': ['Jool:capture', 160, '', 700],
    'Bop:intercept': ['Jool:capture', 220, '', 2440],
    'Tylo:intercept': ['Jool:capture', 400],
    'Vall:intercept': ['Jool:capture', 620],
    'Laythe:intercept': ['Jool:capture', 930],
    'Laythe:orbit': ['Laythe:intercept', 890, 'out'],
    'Laythe:surface': ['Laythe:orbit', 2900, 'out'],
    'Eeloo:intercept': ['Kerbin:escape', 1140, 'in', 1330],
    'Sun:capture': ['Kerbin:escape', 6000, 'in'],
    'Sun:orbit': ['Sun:capture', 13700, 'out'],
    'Sun:surface': ['Sun:orbit', 67000, 'out'],
  };
  // Bodies without air: [intercept -> low orbit, low orbit -> surface].
  const airless = {
    Mun: [280, 580], Minmus: [150, 180], Moho: [2400, 870], Gilly: [410, 30],
    Ike: [150, 390], Dres: [1300, 430], Pol: [810, 130], Bop: [890, 230],
    Tylo: [1050, 2270], Vall: [850, 860], Eeloo: [1370, 620],
  };
  for (const [name, [toOrbit, toSurface]] of Object.entries(airless)) {
    legs[name + ':orbit'] = [name + ':intercept', toOrbit];
    legs[name + ':surface'] = [name + ':orbit', toSurface];
  }
  // Altitude of the map's low orbits, km.
  const lowOrbit = {
    Sun: 610, Moho: 20, Eve: 100, Gilly: 10, Kerbin: 80, Mun: 14, Minmus: 10,
    Duna: 60, Ike: 10, Dres: 12, Jool: 210, Laythe: 60, Vall: 15, Tylo: 10,
    Bop: 30, Pol: 10, Eeloo: 10,
  };

  function chain(stop) { // the stop and every stop between it and Kerbin's surface
    const list = [stop];
    while (legs[stop]) { stop = legs[stop][0]; list.push(stop); }
    return list;
  }

  return {
    has(body) { return body in lowOrbit; },
    lowOrbit(body) { return lowOrbit[body]; },
    /**
     * Sums the legs between two stops ('Duna:orbit'): the vacuum total, the total
     * with every aerobraking leg counted as zero, and the plane changes.
     * Null when the map lacks either stop.
     */
    between(from, to) {
      const known = (stop) => stop === 'Kerbin:surface' || stop in legs;
      if (!known(from) || !known(to)) return null;
      const up = chain(from);
      const down = chain(to);
      const meet = down.findIndex((stop) => up.includes(stop));
      const sum = { dv: 0, aero: 0, plane: 0 };
      const add = (stop, direction) => {
        const [, dv, aero, plane] = legs[stop];
        sum.dv += dv;
        if (aero !== direction) sum.aero += dv;
        sum.plane += plane || 0;
      };
      for (const stop of up.slice(0, up.indexOf(down[meet]))) add(stop, 'in');
      for (const stop of down.slice(0, meet)) add(stop, 'out');
      return sum;
    },
  };
})();

// ------------------------------------------------------------------ bodies bar

// Banner with the node execution buttons, then the star, the planets and their
// moons. It stays up without the game, built from the list of bodies the game
// last sent. Clicking a body selects it as the start for delta-v estimates,
// shown under every other body, and moves the focus of the game's map view to
// it; the focused one is highlighted.
const bodiesBar = (() => {
  const buttons = new Map(); // body name -> button
  const images = new Map();  // body name -> img
  const figures = new Map(); // body name -> element holding the delta-v lines
  const slots = new Map();   // body name -> place under the button for "Switch to"
  const pictures = store.get('pictures', {}); // body name -> small data: URL
  let imageVersion = 0;
  let vesselButton = null;
  let vesselGroup = null;
  let vesselName = null;
  let vesselFigure = null; // blank lines, so its name lines up with the bodies'
  let vesselDisc = null;
  let vesselType = null;
  const hereMark = el('span', { class: 'here-mark' }); // sits on the body the vessel is at
  let executeButton = null;
  let abortButton = null;
  let pauseButton = null;
  let pauseArmed = false;
  let legend = null;     // head of the info box: what the numbers are, and the switches
  let legendLines = null; // its labels, one beside each line of numbers
  let listJson = '';
  let mapOn = false;
  let canShow = false; // the game can open a map on a body from where it is now
  let origin = store.get('dv.origin', null); // the body clicked, if any
  let hereBody = null; // the body the vessel is at
  let expanded = store.get('dv.expanded', false);
  let aerobraking = store.get('dv.aero', false);
  // The aerobraking switch is in the expanded view, and only counts there.
  const withAero = () => expanded && aerobraking;
  let saveTimer = 0;

  const group = (n) => String(Math.round(n)).replace(/\B(?=(\d{3})+$)/g, ' ');

  // The numbers are always there: counted from the body clicked, else from where
  // the vessel is, else from Kerbin.
  function startBody() {
    for (const name of [origin, hereBody, 'Kerbin']) {
      if (name && buttons.has(name) && DV_MAP.has(name)) return name;
    }
    return null;
  }

  function select(name) {
    // Without the map view open there is nothing to focus; that is not an error.
    if (mapOn) run('map.focus', { kind: 'body', name });
    origin = origin === name ? null : name;
    store.set('dv.origin', origin);
    showDeltaV();
    showSwitch();
  }

  // Keeps a small copy of each picture, so the bar has them without the game.
  function keepPicture(name, img) {
    if (img.src.startsWith('data:')) return;
    try {
      const canvas = el('canvas', { width: 96, height: 96 });
      canvas.getContext('2d').drawImage(img, 0, 0, 96, 96);
      pictures[name] = canvas.toDataURL('image/jpeg', 0.85);
      clearTimeout(saveTimer);
      saveTimer = setTimeout(() => store.set('pictures', pictures), 1000);
    } catch (e) { /* the picture is only missing while offline */ }
  }

  function bodyButton(name, cls) {
    // The picture is filled in once the game has rendered it (see update).
    const img = el('img', { alt: '', draggable: 'false' });
    img.addEventListener('load', () => { img.classList.add('ready'); keepPicture(name, img); });
    if (pictures[name]) img.src = pictures[name];
    const figure = el('span', { class: 'dv' });
    const b = el('button', { class: 'body ' + cls, onclick: () => select(name) },
      el('span', { class: 'disc' }, img), el('span', {}, name), figure);
    const slot = el('span', { class: 'slot' });
    buttons.set(name, b);
    images.set(name, img);
    figures.set(name, figure);
    slots.set(name, slot);
    return el('span', { class: 'cell' }, b, slot);
  }

  function build(stars) {
    const bar = $('#bodies');
    buttons.clear();
    images.clear();
    figures.clear();
    slots.clear();
    // The vessel being flown is a cell like the bodies: a click shows it in the
    // map, opening the map view if it is not up.
    vesselName = el('span', { class: 'name' });
    vesselFigure = el('span', { class: 'dv' });
    vesselDisc = el('span', { class: 'disc ship' });
    vesselType = null;
    const ship = vesselDisc;
    vesselButton = el('button', {
      class: 'body planet vessel',
      onclick: () => run(mapOn ? 'map.focus' : 'map.show', { kind: 'vessel' }),
    }, ship, vesselName, vesselFigure);
    vesselGroup = el('span', { class: 'group vessel-group', hidden: true },
      el('span', { class: 'cell' }, vesselButton, el('span', { class: 'slot' })));
    executeButton = el('button', {
      class: 'action', onclick: () => run('exec.start', { all: false }),
    }, 'Execute next node');
    abortButton = el('button', {
      class: 'action danger', onclick: () => run('exec.abort'),
    }, 'Abort node execution');
    pauseButton = el('input', { type: 'checkbox' });
    pauseButton.addEventListener('change', () => {
      run('node.pauseBefore', { on: pauseButton.checked });
    });
    bar.replaceChildren(
      el('span', { class: 'stack' }, executeButton, abortButton,
        el('label', {
          class: 'toggle',
          title: 'Pauses the game one minute before the next maneuver node, also from time warp',
        }, pauseButton, 'Pause before node')),
      el('span', { class: 'divider' }));
    // First come the labels of the numbers under the bodies, with their switches.
    legend = el('span', { class: 'head' });
    legendLines = el('span', { class: 'dv' });
    // The boxes have a row of their own: they are as tall as each other, not as
    // the buttons to their left.
    const row = el('span', { class: 'boxes' });
    bar.append(row);
    row.append(el('span', { class: 'group legend' }, el('span', { class: 'cell' },
      el('span', { class: 'infobox' }, legend, legendLines), el('span', { class: 'slot' }))));
    row.append(vesselGroup);
    for (const star of stars) {
      row.append(el('span', { class: 'group' }, bodyButton(star.name, 'planet')));
      for (const planet of star.children) {
        const box = el('span', { class: 'group' }, bodyButton(planet.name, 'planet'));
        for (const moon of planet.children) {
          box.append(bodyButton(moon.name, 'moon'));
          // Moons of moons, if a planet pack has them, follow their parent.
          for (const sub of moon.children) box.append(bodyButton(sub.name, 'moon'));
        }
        row.append(box);
      }
    }
    imageVersion = 0;
    setFlight(false);
    showDeltaV();
    showSwitch();
  }

  // Outside the map view a click cannot move the map, so the info box offers a
  // button that opens the map (or the tracking station) on the selected body.
  function showSwitch() { showDeltaV(); }

  // A body's figure for one destination: the vacuum number and, when asked for,
  // the number with aerobraking under it (blank when braking saves nothing).
  function lines(sum, title) {
    const row = el('span', { class: 'line', title: title || '' }, sum ? group(sum.dv) : ' ');
    if (!withAero()) return [row];
    return [row, el('span', { class: 'line aero', title: 'With aerobraking' },
      sum && sum.aero < sum.dv ? group(sum.aero) : ' ')];
  }

  // The info box's label for one figure, with the same number of lines.
  function labels(text) {
    const row = el('span', { class: 'line' }, text);
    return withAero() ? [row, el('span', { class: 'line aero' }, 'with aerobraking:')] : [row];
  }

  function showDeltaV() {
    const base = startBody();
    const on = !!base;
    $('#bodies').classList.toggle('dv-on', on);
    for (const [name, b] of buttons) b.classList.toggle('origin', name === base);
    // Expanded, the last line is the aerobraking switch's, empty under the bodies.
    const lineCount = (withAero() ? 2 : 1) * (expanded ? 3 : 1) + (expanded ? 2 : 0);
    const blank = () => Array.from({ length: lineCount },
      () => el('span', { class: 'line' }, '\u00a0'));
    vesselName.style.setProperty('--lines', 1 + lineCount);

    const box = el('input', { type: 'checkbox', checked: aerobraking });
    box.addEventListener('change', () => {
      aerobraking = box.checked;
      store.set('dv.aero', aerobraking);
      showDeltaV();
    });
    const selected = origin && buttons.has(origin) ? origin : null;
    legend.replaceChildren(
      el('span', { class: 'switches' },
        el('button', {
          class: 'small',
          onclick: () => { expanded = !expanded; store.set('dv.expanded', expanded); showDeltaV(); },
        }, expanded ? 'Less \u25b4' : 'More \u25be')),
      // Outside the map view a click cannot move the map; this opens it there.
      canShow && selected
        ? el('button', {
          class: 'small go', title: 'Open the map on ' + selected,
          onclick: () => run('map.show', { name: selected }),
        }, 'Open map')
        : '');
    legendLines.title = on
      ? 'In m/s, starting from low ' + base + ' orbit (' + DV_MAP.lowOrbit(base) + ' km). '
        + 'Click a body to start from it.'
      : 'In m/s, from the low orbit of the body you click';
    const legendRows = labels('\u0394v to low orbit:');
    if (expanded) {
      legendRows.push(...labels('\u0394v to the surface:'), ...labels('\u0394v for a flyby:'),
        el('span', { class: 'line' }, 'plane change up to:'),
        el('label', {
          class: 'line', title: 'Also show the total with the aerobraking legs counted as zero',
        }, box, el('span', { class: 'aero' }, 'Aerobrake')));
    }
    legendLines.replaceChildren(...legendRows);

    if (!on) {
      for (const figure of figures.values()) figure.replaceChildren(...blank());
      return;
    }
    const from = base + ':orbit';
    for (const [name, figure] of figures) {
      if (!DV_MAP.has(name)) { figure.replaceChildren(...blank()); continue; }
      const orbit = DV_MAP.between(from, name + ':orbit');
      const where = 'low ' + name + ' orbit (' + DV_MAP.lowOrbit(name) + ' km)';
      // The start body reads as the first leg of the trip: from its surface up
      // to the low orbit that every other number is counted from.
      const start = name === base;
      const rows = lines(start ? null : orbit, 'To ' + where);
      if (start) {
        const up = DV_MAP.between(name + ':surface', from);
        rows[0] = el('span', { class: 'line', title: 'Taking off: surface to ' + where },
          '\u2191' + group(up.dv));
      }
      if (expanded) {
        const flyby = start ? null : DV_MAP.between(from, name + ':intercept');
        const land = lines(start ? null : DV_MAP.between(from, name + ':surface'),
          'To the surface of ' + name);
        if (start) {
          land[0] = el('span', { class: 'line what', title: 'The trip starts on the surface' },
            'start');
        }
        rows.push(
          ...land,
          ...lines(flyby, 'To an encounter with ' + name + ', without capturing'),
          el('span', { class: 'line', title: 'Largest plane change that may come on top' },
            orbit.plane ? '+' + group(orbit.plane) : ' '),
          el('span', { class: 'line' }, '\u00a0'));
      }
      figure.replaceChildren(...rows);
    }
  }

  function setFlight(on) {
    if (!vesselButton) return;
    vesselGroup.hidden = !on;
    if (!on) pauseButton.disabled = true;
  }

  function useList(stars) {
    const json = JSON.stringify(stars);
    if (!Array.isArray(stars) || json === listJson) return;
    listJson = json;
    store.set('bodies', stars);
    build(stars);
  }

  const cached = store.get('bodies', null);
  if (cached) useList(cached);
  $('#bodies').hidden = !cached;
  // The game has no bodies yet while it loads, so a refused request is tried again.
  let listRetry = null;
  const loadList = () => {
    clearTimeout(listRetry);
    send('body.list').then((stars) => {
      useList(stars);
      $('#bodies').hidden = false;
    }).catch(() => { listRetry = setTimeout(loadList, 5000); });
  };
  connectHooks.push(loadList);

  return {
    /** Called with every telemetry message, and with null when the game is gone. */
    update(t) {
      t = t || {};
      // Shown in the header, where it takes no room when the game runs.
      $('#paused').hidden = !(t.flight && t.paused);
      if (!vesselButton) return;
      setFlight(!!t.flight);
      const map = t.map || {};
      mapOn = !!map.enabled;
      const could = (!!t.flight || t.scene === 'SPACECENTER') && !mapOn;
      if (could !== canShow) { canShow = could; showSwitch(); }
      if (map.images && map.images !== imageVersion) {
        imageVersion = map.images;
        for (const [name, img] of images) {
          img.src = '/body/' + encodeURIComponent(name) + '.png?v=' + imageVersion;
        }
      }
      $('#bodies').classList.toggle('map-off', !mapOn);
      for (const [name, b] of buttons) b.classList.toggle('active', map.focusBody === name);
      vesselButton.classList.toggle('active', !!map.focusVessel);
      const name = t.flight && t.vessel ? t.vessel.name : '';
      setText(vesselName, name);
      vesselButton.title = name + (mapOn ? ': focus the map on it' : ': show it in the map');
      // The vessel's type icon, also shown small on the body the vessel is at.
      const type = t.flight && t.vessel ? t.vessel.type : null;
      if (type && type !== vesselType) {
        vesselType = type;
        vesselDisc.innerHTML = hereMark.innerHTML = VesselIcons.html(type);
      }
      // The vessel's box is kept exactly as tall as a planet's.
      const planet = $('#bodies button.body.planet:not(.vessel)');
      const height = planet ? planet.offsetHeight + 'px' : '';
      if (vesselButton.style.height !== height) vesselButton.style.height = height;
      const here = t.flight && t.vessel ? t.vessel.body : null;
      if (here !== hereBody) { hereBody = here; showDeltaV(); }
      const at = t.flight && t.vessel ? buttons.get(t.vessel.body) : null;
      if (!at) hereMark.remove();
      else if (hereMark.parentNode !== at) at.append(hereMark);
      const state = executionState(t);
      executeButton.classList.toggle('active', state.executing);
      executeButton.disabled = !state.canExecute;
      abortButton.disabled = !state.executing;
      pauseArmed = !!(t.flight && t.pauseBeforeNode);
      pauseButton.checked = pauseArmed;
      pauseButton.disabled = !pauseArmed && state.nodes === 0;
      pauseButton.parentNode.classList.toggle('off', pauseButton.disabled);
    },
  };
})();

// ------------------------------------------------------------- vessel switcher

// Shown in flight view (not the map) while other vessels are within loading
// range: one button per vessel, nearest first, to take control of it.
const vesselSwitcher = (() => {
  const TYPES_LAST = new Set(['Debris', 'Flag', 'SpaceObject', 'DroppedPart']);
  let key = '';
  const distances = new Map(); // vessel id -> span

  return {
    update(t) {
      const bar = $('#nearby');
      const list = (t.nearby || []).slice().sort((a, b) =>
        (TYPES_LAST.has(a.type) - TYPES_LAST.has(b.type)) || (a.distance - b.distance));
      const show = list.length > 0 && !(t.map && t.map.enabled);
      bar.hidden = !show;
      if (!show) return;

      const activeName = t.vessel ? t.vessel.name : '';
      const newKey = activeName + (t.vessel ? t.vessel.type : '') + '|' +
        list.map((v) => v.id + v.name + v.type).join('|');
      if (newKey !== key) {
        key = newKey;
        distances.clear();
        bar.replaceChildren(
          el('span', { class: 'muted' }, 'Vessels'),
          el('span', { class: 'current', title: 'The vessel you are controlling' },
            t.vessel ? typeIcon(t.vessel.type) : '',
            el('span', { class: 'name', title: activeName }, activeName)));
        for (const v of list) {
          const dist = el('span', { class: 'dist' });
          distances.set(v.id, dist);
          bar.append(el('button', {
            class: TYPES_LAST.has(v.type) ? 'minor' : '',
            title: v.type,
            onclick: () => run('vessel.switch', { id: v.id }),
          }, typeIcon(v.type), el('span', { class: 'name', title: v.name }, v.name), dist));
        }
      }
      for (const v of list) setText(distances.get(v.id), F.dist(v.distance));
    },
  };
})();

// -------------------------------------------------------------- recent vessels

// The craft flown most recently, newest first; a click goes and flies one. This
// panel also works at the space center and in the tracking station.
/** The small icon of a vessel type, for lists and buttons. */
function typeIcon(type) {
  const span = el('span', { class: 'type-icon', title: type });
  span.innerHTML = VesselIcons.html(type);
  return span;
}

// A crew marker like the game's own: a suited Kerbal in bright green, with the
// helmet as a ring around the head.
function kerbalIcon(title) {
  const span = el('span', { class: 'kerbal', title });
  span.innerHTML = '<svg viewBox="0 0 16 20" width="13" height="16" aria-hidden="true">' +
    '<g fill="#2ee01a">' +
    '<circle cx="8" cy="6.500" r="5.100" fill="none" stroke="#2ee01a" stroke-width="1.300"/>' +
    '<rect x="1.200" y="5.300" width="1.500" height="2.600" rx="0.500"/>' +
    '<rect x="13.300" y="5.300" width="1.500" height="2.600" rx="0.500"/>' +
    '<rect x="5.700" y="3.600" width="4.600" height="8.400" rx="1.600"/>' +
    '<rect x="4.500" y="11.200" width="7" height="4.600" rx="1"/>' +
    '<rect x="4.800" y="15" width="2.600" height="4.400" rx="0.600"/>' +
    '<rect x="8.600" y="15" width="2.600" height="4.400" rx="0.600"/>' +
    '</g></svg>';
  return span;
}

const recentPanel = (() => {
  let box;
  let key = null;
  return {
    id: 'recent', title: 'Recent vessels', always: true,
    build(body) { box = el('div', { class: 'vessel-list' }); body.append(box); },
    update(t) {
      const list = t.recent || [];
      const newKey = list.map((v) =>
        v.id + v.name + v.type + v.body + v.where + v.active + v.crew).join('|');
      if (newKey === key) return;
      key = newKey;
      box.replaceChildren();
      if (list.length === 0) box.append(el('p', { class: 'muted' }, 'No vessels'));
      for (const v of list) {
        box.append(el('button', {
          class: v.active ? 'current' : '',
          disabled: !!v.active,
          title: v.active ? 'The vessel you are controlling' : v.type + ': fly this vessel',
          onclick: () => run('vessel.fly', { id: v.id }),
        }, typeIcon(v.type),
        el('span', { class: 'name', title: v.name }, v.name),
        v.body ? el('span', { class: 'at' }, '(' + v.body + ')') : '',
        v.crew > 0 ? kerbalIcon(v.crew + (v.crew === 1 ? ' Kerbal' : ' Kerbals') + ' aboard') : '',
        el('span', { class: 'where' }, v.where)));
      }
    },
  };
})();

// ------------------------------------------------------------ assigned crew

// Every Kerbal who is aboard a vessel; a click goes and flies that vessel.
const crewPanel = (() => {
  let box;
  let key = null;
  return {
    id: 'crew', title: 'Assigned crew', always: true,
    build(body) { box = el('div', { class: 'vessel-list crew-list' }); body.append(box); },
    update(t) {
      const list = t.crew || [];
      const newKey = list.map((k) =>
        k.name + k.trait + k.level + k.vesselId + k.vessel + k.body + k.active).join('|');
      if (newKey === key) return;
      key = newKey;
      box.replaceChildren();
      if (list.length === 0) box.append(el('p', { class: 'muted' }, 'Nobody is on a mission'));
      for (const k of list) {
        // Tourists and Kerbals awaiting rescue have no level worth showing.
        const role = k.kind === 'Crew' ? k.trait + ' ' + '\u2605'.repeat(k.level) : k.trait;
        box.append(el('button', {
          class: k.active ? 'current' : '',
          disabled: !!k.active,
          title: k.active ? k.name + ' is aboard the vessel you are controlling'
            : 'Fly ' + k.vessel,
          onclick: () => run('vessel.fly', { id: k.vesselId }),
        }, kerbalIcon(role),
        el('span', { class: 'lines' },
          el('span', { class: 'who' }, k.name, el('span', { class: 'role' }, ' ' + role)),
          el('span', { class: 'aboard' }, typeIcon(k.vesselType),
            el('span', { class: 'name', title: k.vessel }, k.vessel),
            k.body ? el('span', { class: 'at' }, '(' + k.body + ')') : ''))));
      }
    },
  };
})();

// ------------------------------------------------------------- alarm clock

// The alarms of the game's own alarm clock and of the Kerbal Alarm Clock mod,
// shown here. They are made, changed and removed in the game.
const alarmsPanel = (() => {
  let list, missing;
  let key = null;
  const countdowns = new Map(); // alarm id -> [span, ut]

  return {
    id: 'alarms', title: 'Alarm clock', always: true,
    needs: {
      mod: ALARM_CLOCK,
      text: 'Optional. The panel shows the alarms of the game\'s own alarm clock ' +
        'and, when it is installed, of the Kerbal Alarm Clock mod. Alarms are ' +
        'added, changed and deleted in the game.',
    },
    build(body) {
      missing = el('p', { class: 'muted', hidden: true },
        'The alarm clock is not available here.');
      list = el('div', { class: 'alarm-list' });
      body.append(missing, list);
    },
    update(t) {
      const info = t.alarms || {};
      missing.hidden = info.available !== false;
      list.hidden = !info.available;
      if (!info.available) return;

      const alarms = info.list || [];
      const newKey = alarms.map((a) => a.id + a.name + a.ut + a.vessel + a.active).join('|');
      if (newKey !== key) {
        key = newKey;
        countdowns.clear();
        list.replaceChildren();
        if (alarms.length === 0) list.append(el('p', { class: 'muted' }, 'No alarms'));
        for (const a of alarms) {
          const left = el('span', { class: 'left' });
          countdowns.set(a.id, [left, a.ut]);
          const buttons = el('span', { class: 'buttons' },
            el('button', { class: 'small', title: 'Time warp to this alarm',
              onclick: () => run('warp.to', { ut: a.ut }) }, 'Warp'));
          if (a.vesselId && !a.active) {
            buttons.append(el('button', { class: 'small', title: 'Fly ' + a.vessel,
              onclick: () => run('vessel.fly', { id: a.vesselId }) }, 'Fly'));
          }
          list.append(el('div', {
            class: 'alarm', title: [a.source, a.notes].filter(Boolean).join(': '),
          },
            el('span', { class: 'name' }, a.name,
              a.vessel && !a.name.includes(a.vessel)
                ? el('span', { class: 'muted' }, ' ' + a.vessel) : ''),
            left, buttons));
        }
      }
      for (const [span, ut] of countdowns.values()) {
        const remaining = ut - t.ut;
        setText(span, remaining > 0 ? F.time(Math.floor(remaining)) : 'passed');
        span.classList.toggle('due', remaining <= 0);
      }
    },
  };
})();

// --------------------------------------------------------------------- saves

// The save files of the game being played, newest first. The list is asked for
// now and then, as reading the folder is not something to do five times a second.
const savesPanel = (() => {
  const REFRESH_MS = 10000;
  let box;
  let asked = 0;
  let saves = [];
  let key = null;
  const ages = []; // [span, time saved]

  function ago(ms) {
    const minutes = Math.floor((Date.now() - ms) / 60000);
    if (minutes < 1) return 'just now';
    if (minutes < 60) return minutes + ' min ago';
    if (minutes < 24 * 60) return Math.floor(minutes / 60) + ' h ago';
    return new Date(ms).toLocaleString(undefined,
      { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
  }

  // Loading throws away what was played since, so it is asked about first, with
  // the offer to keep the current state as a new save.
  let dialog, dialogText, dialogBackup, dialogSave = null;
  function askLoad(s) {
    if (!dialog) {
      dialogText = el('p');
      dialogBackup = el('input', { type: 'checkbox' });
      dialog = el('dialog', { class: 'confirm' },
        el('h3', {}, 'Load this save?'),
        dialogText,
        el('p', { class: 'warn' },
          'The game goes back to that moment. Everything since your last save is lost.'),
        el('label', { class: 'check' }, dialogBackup,
          ' First save the current state as a backup'),
        el('div', { class: 'row end' },
          el('button', { onclick: () => dialog.close() }, 'Cancel'),
          el('button', { class: 'danger', onclick: () => {
            dialog.close();
            load(dialogSave, dialogBackup.checked);
          } }, 'Load')));
      document.body.append(dialog);
    }
    dialogSave = s;
    dialogBackup.checked = false;
    setText(dialogText, '\u201c' + s.name + '\u201d' +
      (F.ok(s.ut) ? ', game date ' + F.date(s.ut) : '') + ', saved ' + ago(s.saved) + '.');
    dialog.showModal();
  }

  function load(s, backup) {
    send('saves.load', { name: s.name, backup }).then((made) => {
      toast(made ? 'Saved \u201c' + made + '\u201d, loading ' + s.name : 'Loading ' + s.name);
      asked = 0;
    }).catch((e) => toast(e.message));
  }

  function show() {
    const newKey = saves.map((s) => s.name + s.saved).join('|');
    if (newKey !== key) {
      key = newKey;
      ages.length = 0;
      box.replaceChildren();
      if (saves.length === 0) box.append(el('p', { class: 'muted' }, 'No saves'));
      for (const s of saves) {
        const age = el('span', { class: 'left' });
        ages.push([age, s.saved]);
        const facts = [];
        if (F.ok(s.ut)) facts.push(F.date(s.ut));
        if (F.ok(s.vessels)) facts.push(s.vessels + ' vessels');
        box.append(el('div', { class: 'save', title: facts.join(', ') },
          el('span', { class: 'lines' },
            el('span', { class: 'name' }, s.name),
            el('span', { class: 'when' }, (F.ok(s.ut) ? F.date(s.ut) + ' \u00b7 ' : ''), age)),
          el('button', { class: 'small', title: 'Load this save', onclick: () => askLoad(s) },
            'Load')));
      }
    }
    for (const [span, saved] of ages) setText(span, ago(saved));
  }

  connectHooks.push(() => { asked = 0; });
  return {
    id: 'saves', title: 'Recent saves', always: true,
    build(body) { box = el('div', { class: 'saves' }); body.append(box); },
    update() {
      if (Date.now() - asked > REFRESH_MS) {
        asked = Date.now();
        send('saves.list').then((r) => { saves = r.saves || []; show(); }).catch(() => {});
      }
      show();
    },
  };
})();

// ------------------------------------------------------------ space program

const programPanel = readoutPanel('program', 'Space program', [
  ['Date', (t) => F.date(t.ut)],
  ['Game mode', (t) => t.program.mode.replace(/_/g, ' ').toLowerCase()],
  ['Funds', (t) => (F.ok(t.program.funds) ? F.num(t.program.funds, 0) : HIDE_ROW)],
  ['Science', (t) => (F.ok(t.program.science) ? F.num(t.program.science, 1) : HIDE_ROW)],
  ['Reputation', (t) => (F.ok(t.program.reputation) ? F.num(t.program.reputation, 0) : HIDE_ROW)],
  ['Vessels', (t) => t.program.vessels + ' (+' + t.program.debris + ' debris)'],
  ['Kerbals', (t) => (F.ok(t.program.crewAvailable)
    ? t.program.crewAvailable + ' available, ' + t.program.crewAssigned + ' on missions'
    : HIDE_ROW)],
], true);

// Accepted contracts, nearest deadline first; click one to see its objectives.
const contractsPanel = (() => {
  const MARK = { Complete: '✓', Failed: '✗', Incomplete: '○' };
  const open = new Set();
  const deadlines = new Map(); // contract id -> [span, ut]
  let box;
  let key = null;
  return {
    id: 'contracts', title: 'Contracts', always: true,
    build(body) { box = el('div', { class: 'contracts' }); body.append(box); },
    update(t) {
      const list = t.contracts || [];
      const newKey = t.contracts == null ? 'none' : list.map((c) =>
        c.id + c.title + c.parameters.map((p) => p.title + p.state).join()).join('|');
      if (newKey !== key) {
        key = newKey;
        deadlines.clear();
        box.replaceChildren();
        if (list.length === 0) {
          box.append(el('p', { class: 'muted' },
            t.contracts == null ? 'This game has no contracts' : 'No accepted contracts'));
        }
        for (const c of list) {
          const due = el('span', { class: 'left' });
          if (c.deadline > 0) deadlines.set(c.id, [due, c.deadline]);
          const rewards = [];
          if (c.funds) rewards.push(F.num(c.funds, 0) + ' funds');
          if (c.science) rewards.push(F.num(c.science, 0) + ' science');
          if (c.reputation) rewards.push(F.num(c.reputation, 0) + ' reputation');
          const details = el('details', { open: open.has(c.id) },
            el('summary', {}, el('span', { class: 'name' }, c.title), due),
            el('p', { class: 'muted' }, [c.agent, rewards.join(', ')].filter(Boolean).join(' · ')),
            el('ul', {}, ...c.parameters.map((p) => el('li', { class: p.state.toLowerCase() },
              el('span', { class: 'mark' }, MARK[p.state] || '○'),
              ' ' + p.title + (p.optional ? ' (optional)' : '')))));
          details.addEventListener('toggle', () => {
            if (details.open) open.add(c.id); else open.delete(c.id);
          });
          box.append(details);
        }
      }
      for (const [span, ut] of deadlines.values()) setText(span, F.time(Math.floor(ut - t.ut)));
    },
  };
})();

// --------------------------------------------------------------------- layout

const PANELS = [nodesPanel, plannerPanel, readoutsPanel, orbitPanel, surfacePanel,
  vesselPanel, stagesPanel, targetPanel, resourcesPanel, recentPanel, crewPanel, alarmsPanel,
  programPanel, contractsPanel, savesPanel];
// Every panel belongs to one group, shown by its tint: from what the Kerbal at
// the controls sees, out to what only the player outside the game knows about.
const PANEL_GROUPS = [
  { id: 'flight', title: 'This vessel',
    panels: ['orbit', 'surface', 'vessel', 'stages', 'resources', 'target', 'readouts'] },
  { id: 'plan', title: 'Maneuvers', panels: ['nodes', 'planner'] },
  { id: 'fleet', title: 'Fleet', panels: ['recent', 'crew', 'alarms'] },
  { id: 'game', title: 'Outside the game', panels: ['program', 'contracts', 'saves'] },
];
function groupOf(panelId) {
  return PANEL_GROUPS.find((g) => g.panels.includes(panelId)) || PANEL_GROUPS[0];
}

// The arrangement (which panels are shown, which are collapsed and where they
// sit) is remembered separately for each situation in the game, and follows the
// game from one to the other.
const SITUATIONS = {
  flight: 'Flight', center: 'Space center', tracking: 'Tracking station', editor: 'Editor',
};
function situationOf(t) {
  if (t.flight) return 'flight';
  if (t.scene === 'TRACKSTATION') return 'tracking';
  if (t.scene === 'EDITOR') return 'editor';
  return 'center';
}
let situation = store.get('situation', 'flight');
if (!SITUATIONS[situation]) situation = 'flight';

// A situation that has nothing saved yet starts from the arrangement that was
// saved before there were situations.
function layoutGet(key, def) {
  const own = store.get(key + '@' + situation, null);
  return own != null ? own : store.get(key, def);
}
function layoutSet(key, value) {
  store.set(key + '@' + situation, value);
}

const hidden = new Set(layoutGet('hidden', []));
const collapsed = new Set(layoutGet('collapsed', []));
const sections = new Map();
const panelStateAppliers = []; // set each panel's shown/collapsed state on screen

// Panels sit in columns and can be dragged by their title bar to any position in
// any column. The arrangement is remembered separately for each column count, so
// a narrow window and a wide one each keep their own layout.
const COLUMN_WIDTH = 340;
let columnCount = 0;

function columnsWanted() {
  return Math.max(1, Math.floor(window.innerWidth / COLUMN_WIDTH));
}

function currentLayout() {
  return [...$('#panels').children].map(
    (col) => [...col.children].map((section) => section.dataset.panel));
}

function arrangeColumns(force) {
  const n = columnsWanted();
  if (n === columnCount && force !== true) return;
  const main = $('#panels');
  // Without a saved layout for this width, keep the current reading order.
  const previous = columnCount ? currentLayout() : [PANELS.map((p) => p.id)];
  columnCount = n;

  let layout = layoutGet('layout.' + n, null);
  if ((!Array.isArray(layout) || layout.length !== n) && previous.length === n) {
    layout = previous; // nothing saved for this situation: leave the panels where they are
  } else if (!Array.isArray(layout) || layout.length !== n) {
    layout = Array.from({ length: n }, () => []);
    const longest = Math.max(...previous.map((col) => col.length));
    let k = 0;
    for (let row = 0; row < longest; row++) {
      for (const col of previous) {
        if (row < col.length) layout[k++ % n].push(col[row]);
      }
    }
  }

  const columns = Array.from({ length: n }, () => el('div', { class: 'column' }));
  const placed = new Set();
  layout.forEach((ids, c) => {
    for (const id of ids) {
      if (!sections.has(id) || placed.has(id)) continue;
      placed.add(id);
      columns[c].append(sections.get(id));
    }
  });
  // Panels added since the layout was saved go to the shortest column.
  for (const p of PANELS) {
    if (placed.has(p.id)) continue;
    const shortest = columns.reduce((a, b) => (b.children.length < a.children.length ? b : a));
    shortest.append(sections.get(p.id));
  }
  main.replaceChildren(...columns);
}

function enableDrag(section, handle) {
  let start = null;   // pointer position at press
  let dragging = false;

  handle.addEventListener('pointerdown', (ev) => {
    if (ev.button !== 0) return;
    start = { x: ev.clientX, y: ev.clientY };
    // Listen on the window: moving the panel in the page while dragging would
    // otherwise make the title bar lose the pointer and miss the release.
    window.addEventListener('pointermove', onMove);
    window.addEventListener('pointerup', finish);
    window.addEventListener('pointercancel', finish);
    ev.preventDefault();
  });

  function onMove(ev) {
    if (!start) return;
    if (!dragging) {
      if (Math.hypot(ev.clientX - start.x, ev.clientY - start.y) < 6) return;
      dragging = true;
      section.classList.add('dragging');
      document.body.classList.add('drag-active');
    }
    // Column under the pointer (nearest one if the pointer is outside them all).
    const columns = [...$('#panels').children];
    let column = columns[0];
    let best = Infinity;
    for (const col of columns) {
      const r = col.getBoundingClientRect();
      const d = ev.clientX < r.left ? r.left - ev.clientX
        : ev.clientX > r.right ? ev.clientX - r.right : 0;
      if (d < best) { best = d; column = col; }
    }
    // Insert before the first visible panel whose middle is below the pointer.
    let before = null;
    for (const other of column.children) {
      if (other === section || other.hidden) continue;
      const r = other.getBoundingClientRect();
      if (ev.clientY < r.top + r.height / 2) { before = other; break; }
    }
    if (before !== section.nextElementSibling || section.parentNode !== column) {
      column.insertBefore(section, before);
    }
  }

  function finish() {
    window.removeEventListener('pointermove', onMove);
    window.removeEventListener('pointerup', finish);
    window.removeEventListener('pointercancel', finish);
    if (dragging) {
      section.classList.remove('dragging');
      document.body.classList.remove('drag-active');
      layoutSet('layout.' + columnCount, currentLayout());
    }
    start = null;
    dragging = false;
  }
}

function showSituation() {
  const label = $('#layoutSituation');
  if (label) setText(label, 'Layout for: ' + SITUATIONS[situation]);
}

/** Switches to the arrangement saved for another situation. */
function setSituation(next) {
  if (next === situation || document.body.classList.contains('drag-active')) return;
  situation = next;
  store.set('situation', situation);
  hidden.clear();
  for (const id of layoutGet('hidden', [])) hidden.add(id);
  collapsed.clear();
  for (const id of layoutGet('collapsed', [])) collapsed.add(id);
  for (const apply of panelStateAppliers) apply();
  arrangeColumns(true);
  showSituation();
}

const needsStatus = []; // [mod, element showing whether it was found]

function showNeeds(t) {
  for (const [mod, status] of needsStatus) {
    const found = t ? mod.found(t) : null;
    const missing = typeof mod.missing === 'function' ? mod.missing(t) : mod.missing;
    setText(status, found == null ? '' : found ? '(found)' : '(' + missing + ')');
    status.className = 'status ' + (found ? 'good' : found === false ? 'bad' : '');
  }
}

function buildLayout() {
  const toggles = $('#panelToggles');
  const toggleLabels = new Map();
  for (const p of PANELS) {
    const body = el('div', { class: 'panel-body' });
    const handle = el('h2', { title: groupOf(p.id).title + ' \u00b7 drag to move' }, p.title,
      el('span', { class: 'grow' }));
    const section = el('section', {
      class: 'panel group-' + groupOf(p.id).id + (p.always ? ' always' : ''),
      id: 'panel-' + p.id, 'data-panel': p.id,
    },
      handle, body);
    if (p.needs) {
      // The row sits between the title bar and the panel's own content.
      const status = el('span', { class: 'status' });
      const info = el('div', { class: 'needs', hidden: true },
        el('p', {}, el('b', {}, 'Uses ' + p.needs.mod.name), ' ', status),
        el('p', {}, p.needs.text),
        el('p', {}, el('a', { href: p.needs.mod.repo, target: '_blank', rel: 'noopener' },
          p.needs.mod.repo.replace('https://', ''))));
      const mark = el('button', {
        class: 'needs-mark', title: 'Uses ' + p.needs.mod.name,
        'aria-expanded': 'false',
        onclick: () => {
          info.hidden = !info.hidden;
          mark.setAttribute('aria-expanded', String(!info.hidden));
        },
      }, '?');
      // A press on the mark must not start dragging the panel.
      mark.addEventListener('pointerdown', (ev) => ev.stopPropagation());
      handle.append(mark);
      section.insertBefore(info, body);
      needsStatus.push([p.needs.mod, status]);
    }
    // Collapsing leaves only the title bar; the panel keeps its place.
    const fold = el('button', { class: 'fold-mark' });
    const setFolded = (on) => {
      section.classList.toggle('collapsed', on);
      fold.textContent = on ? '\u25b8' : '\u25be';
      fold.title = on ? 'Expand' : 'Collapse';
      fold.setAttribute('aria-expanded', String(!on));
    };
    fold.addEventListener('click', () => {
      const on = !section.classList.contains('collapsed');
      setFolded(on);
      if (on) collapsed.add(p.id); else collapsed.delete(p.id);
      layoutSet('collapsed', [...collapsed]);
    });
    fold.addEventListener('pointerdown', (ev) => ev.stopPropagation());
    handle.append(fold);
    setFolded(collapsed.has(p.id));
    p.build(body);
    section.hidden = hidden.has(p.id);
    sections.set(p.id, section);
    enableDrag(section, handle);

    const box = el('input', { type: 'checkbox', checked: !hidden.has(p.id) });
    box.addEventListener('change', () => {
      if (box.checked) hidden.delete(p.id); else hidden.add(p.id);
      section.hidden = !box.checked;
      layoutSet('hidden', [...hidden]);
      if (last) render(last);
    });
    toggleLabels.set(p.id, el('label', {}, box, ' ' + p.title));
    panelStateAppliers.push(() => {
      setFolded(collapsed.has(p.id));
      section.hidden = hidden.has(p.id);
      box.checked = !hidden.has(p.id);
    });
  }
  toggles.append(el('div', { class: 'muted', id: 'layoutSituation' }));
  showSituation();
  // The menu lists the panels by group, each under its tinted heading.
  for (const g of PANEL_GROUPS) {
    toggles.append(el('div', { class: 'group-title group-' + g.id }, g.title));
    for (const id of g.panels) if (toggleLabels.has(id)) toggles.append(toggleLabels.get(id));
  }
  arrangeColumns();
  window.addEventListener('resize', () => arrangeColumns());
  $('#warpCancel').addEventListener('click', () => run('warp.cancel'));
}

let lastExecWarning = null;

function render(t) {
  F.setKerbinTime(t.kerbinTime);
  showNeeds(t);
  setText($('#build'), t.build ? t.build.slice(11) : F.DASH);
  setText($('#version'), t.version ? 'v' + t.version : '');
  if (t.game) setSituation(situationOf(t));
  // Also shown as a message, as the planner panel may be hidden.
  const execWarning = (t.flight && t.exec && t.exec.warning) || null;
  if (execWarning && !lastExecWarning) toast(execWarning);
  lastExecWarning = execWarning;
  if (!t.flight) {
    showNotice('No vessel in flight (' + t.scene.toLowerCase() + ')', true);
    setText($('#vesselName'), 'KerK - Kerbal Kneeboard');
    setText($('#met'), F.DASH);
    setText($('#ut'), t.game ? F.date(t.ut) : F.DASH);
    $('#warpBox').hidden = !(t.game && t.warp > 1.01);
    setText($('#warp'), F.num(t.warp, 0) + '×');
    $('#panels').hidden = !t.game;
    bodiesBar.update(t);
    if (!t.game) return;
    for (const p of PANELS) {
      if (!p.always || hidden.has(p.id)) continue;
      try { p.update(t); } catch (e) { console.error('Panel ' + p.id, e); }
    }
    return;
  }
  showNotice('');
  bodiesBar.update(t);
  vesselSwitcher.update(t);
  setText($('#vesselName'), t.vessel ? t.vessel.name : 'KerK - Kerbal Kneeboard');
  setText($('#met'), t.vessel ? F.time(Math.floor(t.vessel.met)) : F.DASH);
  setText($('#ut'), F.date(t.ut));
  $('#warpBox').hidden = !(t.warp > 1.01);
  setText($('#warp'), F.num(t.warp, 0) + '×');

  for (const p of PANELS) {
    if (hidden.has(p.id)) continue;
    try { p.update(t); } catch (e) { console.error('Panel ' + p.id, e); }
  }
}

buildLayout();
connect();
