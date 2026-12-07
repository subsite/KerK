// Number formatting helpers. Missing values (null/undefined/NaN) render as "–".
'use strict';

const Fmt = (() => {
  const DASH = '–';
  let kerbinTime = true;

  const ok = (x) => typeof x === 'number' && isFinite(x);

  function num(x, decimals = 1) {
    if (!ok(x)) return DASH;
    return x.toLocaleString('en-US', {
      minimumFractionDigits: decimals,
      maximumFractionDigits: decimals,
    });
  }

  function scaled(x, unit, steps) {
    if (!ok(x)) return DASH;
    const a = Math.abs(x);
    for (const [limit, div, prefix, dec] of steps) {
      if (a < limit) return num(x / div, dec) + ' ' + prefix + unit;
    }
    const [, div, prefix, dec] = steps[steps.length - 1];
    return num(x / div, dec) + ' ' + prefix + unit;
  }

  const dist = (m) => scaled(m, 'm', [
    [1e4, 1, '', 1],
    [1e7, 1e3, 'k', 3],
    [1e10, 1e6, 'M', 3],
    [Infinity, 1e9, 'G', 3],
  ]);

  const speed = (v) => (ok(v) ? num(v, 1) + ' m/s' : DASH);
  const dv = (v) => (ok(v) ? num(v, 1) + ' m/s' : DASH);
  const angle = (d, decimals = 2) => (ok(d) ? num(d, decimals) + '°' : DASH);

  const mass = (kg) => scaled(kg, '', [
    [1e3, 1, 'kg', 1],
    [Infinity, 1e3, 't', 3],
  ]);

  const force = (n) => scaled(n, 'N', [
    [1e3, 1, '', 1],
    [1e6, 1e3, 'k', 1],
    [Infinity, 1e6, 'M', 2],
  ]);

  const pressure = (pa) => scaled(pa, 'Pa', [
    [1e3, 1, '', 1],
    [Infinity, 1e3, 'k', 2],
  ]);

  // Durations: "1y 12d 03:04:05". Kerbin days are 6 h and years 426 days.
  function time(s) {
    if (!ok(s)) return DASH;
    const sign = s < 0 ? '-' : '';
    s = Math.abs(s);
    const dayLen = kerbinTime ? 21600 : 86400;
    const yearLen = (kerbinTime ? 426 : 365) * dayLen;
    const y = Math.floor(s / yearLen);
    s -= y * yearLen;
    const d = Math.floor(s / dayLen);
    s -= d * dayLen;
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const sec = s % 60;
    const p2 = (n) => String(n).padStart(2, '0');
    let out = sign;
    if (y) out += y + 'y ';
    if (y || d) out += d + 'd ';
    const secText = (y || d || h) ? p2(Math.floor(sec)) : sec.toFixed(1).padStart(4, '0');
    return out + p2(h) + ':' + p2(m) + ':' + secText;
  }

  // Calendar date from universal time: "Y1, D12, 03:04:05".
  function date(ut) {
    if (!ok(ut)) return DASH;
    const dayLen = kerbinTime ? 21600 : 86400;
    const yearLen = (kerbinTime ? 426 : 365) * dayLen;
    const y = Math.floor(ut / yearLen);
    const rest = ut - y * yearLen;
    const d = Math.floor(rest / dayLen);
    const s = rest - d * dayLen;
    const p2 = (n) => String(Math.floor(n)).padStart(2, '0');
    return `Y${y + 1}, D${d + 1}, ${p2(s / 3600)}:${p2((s % 3600) / 60)}:${p2(s % 60)}`;
  }

  function latLon(deg, pos, neg) {
    if (!ok(deg)) return DASH;
    const a = Math.abs(deg);
    const d = Math.floor(a);
    const m = Math.floor((a - d) * 60);
    const s = ((a - d) * 60 - m) * 60;
    return `${d}° ${String(m).padStart(2, '0')}' ${s.toFixed(1).padStart(4, '0')}" ` +
      (deg >= 0 ? pos : neg);
  }

  return {
    DASH, ok, num, dist, speed, dv, angle, mass, force, pressure, time, date, latLon,
    setKerbinTime(v) { kerbinTime = !!v; },
  };
})();
