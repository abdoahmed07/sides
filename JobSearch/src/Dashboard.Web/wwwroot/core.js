"use strict";

// The core: a sphere of light on Home that shows what Jarvis is doing, with the day
// as a ring around it. WebGL draws the sphere (points, links and turning bands), a plain
// canvas draws the ring: noon at the top, midnight at the bottom, one tick per quarter.
//
// It draws slowly when nothing happens, not at all when it can't be seen, and stands
// still when the phone or the Mac asks for less motion.

const Core = (() => {
  const TAU = Math.PI * 2;
  const COLORS = {
    // [deep, hot] as 0..1 rgb
    orange: [[1.0, 0.34, 0.06], [1.0, 0.86, 0.62]],
    green: [[0.10, 0.72, 0.36], [0.78, 1.0, 0.86]],
    grey: [[0.42, 0.46, 0.54], [0.80, 0.84, 0.90]],
  };

  // ---- Shaders ----

  const HEAD = `
    precision highp float;
    uniform float uTime, uForm, uLevel, uSwirl, uAmp, uScale;
    uniform mat3 uRot;
    varying float vLight;
    varying float vAlong;
    float wave(vec3 p, float t) {
      return sin(p.x * 3.3 + t * .9) * sin(p.y * 2.9 - t * .7) + .5 * sin(p.z * 5.1 + t * 1.3 + p.x * 2.);
    }
    float flyIn(float seed) {
      float f = clamp(uForm * 1.7 - seed * .7, 0., 1.);
      return 1. - pow(1. - f, 3.);
    }
    vec4 place(vec3 p, out float front, out float persp) {
      persp = 1. / (1. - p.z * .24);
      front = smoothstep(-1.15, 1.15, p.z);
      return vec4(p.xy * uScale * persp, 0., 1.);
    }`;

  // Points and the links between them move together: the same place in, the same place out.
  const DOTS = HEAD + `
    attribute vec3 aPos;
    attribute float aSeed;
    uniform float uSize;
    void main() {
      float r = length(aPos);
      vec3 n = aPos / max(r, .001);
      float f = flyIn(aSeed);
      float w = wave(n * 1.4, uTime);
      float rr = r * (1. + uAmp * w * (.35 + .65 * r) + uLevel * .30 * abs(w) * r);
      vec3 p = n * mix(2.4 + aSeed * 1.8, rr, f);
      float a = uSwirl * (.5 + 1.5 * (1. - abs(n.y)));
      p.xz = mat2(cos(a), -sin(a), sin(a), cos(a)) * p.xz;
      float front, persp;
      gl_Position = place(uRot * p, front, persp);
      vLight = mix(.07, 1., front * front) * f * (.72 + .28 * sin(uTime * (1. + aSeed * 2.) + aSeed * 40.));
      vLight *= 1. + uLevel * .5;
      vAlong = 0.;
      gl_PointSize = uSize * mix(.9, 3.1, front) * (.55 + .8 * aSeed) * persp;
    }`;

  const ARCS = HEAD + `
    attribute vec3 aU;
    attribute vec3 aV;
    attribute vec4 aArc; // angle, radius, speed, how far along it is
    uniform mat3 uRot2;
    void main() {
      float f = flyIn(.4);
      float ang = aArc.x + uTime * aArc.z + uSwirl * sign(aArc.z) * 1.4;
      vec3 p = (aU * cos(ang) + aV * sin(ang)) * aArc.y * mix(1.9, 1. + uLevel * .10, f);
      float front, persp;
      gl_Position = place(uRot2 * p, front, persp);
      vLight = mix(.10, 1., front) * f;
      vAlong = aArc.w;
      gl_PointSize = 1.;
    }`;

  const PAINT = `
    precision mediump float;
    uniform vec3 uDeep, uHot;
    uniform float uBright, uDash;
    varying float vLight;
    varying float vAlong;`;
  const DOT_FRAG = PAINT + `
    void main() {
      float d = length(gl_PointCoord - .5);
      float halo = smoothstep(.5, .0, d), heart = smoothstep(.20, .05, d);
      float k = (halo * halo * .55 + heart) * vLight * uBright;
      gl_FragColor = vec4(mix(uDeep, uHot, clamp(vLight * vLight * .55 + heart * vLight * .6, 0., 1.)) * k, k * .5);
    }`;
  const LINE_FRAG = PAINT + `
    void main() {
      float dash = uDash > 0. ? smoothstep(.30, .42, abs(fract(vAlong * uDash) - .5) * 1.) * .92 + .08 : 1.;
      float head = uDash >= 0. ? .22 + .78 * vAlong * vAlong : 1.;
      float k = vLight * uBright * head * dash;
      gl_FragColor = vec4(mix(uDeep, uHot, clamp(vLight * head * .7, 0., 1.)) * k, k * .5);
    }`;

  // ---- Shapes ----

  /** Always the same "random" numbers, so the sphere looks the same every time. */
  function random(seed) {
    let s = seed;
    return () => {
      s = (s + 0x6d2b79f5) | 0;
      let t = Math.imul(s ^ (s >>> 15), 1 | s);
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
  }

  function makeShapes() {
    const rnd = random(7);
    const shell = [];
    const count = 1500;
    for (let i = 0; i < count; i++) {
      const y = 1 - (i / (count - 1)) * 2;
      const r = Math.sqrt(1 - y * y);
      const a = i * Math.PI * (3 - Math.sqrt(5));
      shell.push([Math.cos(a) * r, y, Math.sin(a) * r, rnd()]);
    }
    // A denser mind in the middle.
    const inner = [];
    for (let i = 0; i < 420; i++) {
      const y = rnd() * 2 - 1, a = rnd() * TAU, r = Math.sqrt(1 - y * y), d = .16 + .46 * Math.pow(rnd(), .7);
      inner.push([Math.cos(a) * r * d, y * d, Math.sin(a) * r * d, rnd()]);
    }
    const dots = new Float32Array([...shell, ...inner].flat());

    // Links: some of the points joined to their nearest neighbours, on the shell and inside.
    const links = [];
    const join = (nodes, near, most) => {
      nodes.forEach((p, i) => {
        nodes
          .map((q, j) => [j, (p[0] - q[0]) ** 2 + (p[1] - q[1]) ** 2 + (p[2] - q[2]) ** 2])
          .filter(([j, d]) => j > i && d < near * near)
          .sort((a, b) => a[1] - b[1])
          .slice(0, most)
          .forEach(([j]) => links.push(...p, ...nodes[j]));
      });
    };
    join(shell.filter((_, i) => i % 6 === 0), .30, 3);
    join(inner.filter((_, i) => i % 3 === 0), .30, 3);

    // Thin arcs, and a few broad bands, each turning around its own axis.
    const lines = [], bands = [];
    const frame = () => {
      const y = rnd() * 2 - 1, a = rnd() * TAU, r = Math.sqrt(1 - y * y);
      const n = [Math.cos(a) * r, y, Math.sin(a) * r];
      const h = Math.abs(n[1]) < .9 ? [0, 1, 0] : [1, 0, 0];
      const cross = (p, q) => [p[1] * q[2] - p[2] * q[1], p[2] * q[0] - p[0] * q[2], p[0] * q[1] - p[1] * q[0]];
      const unit = (v) => { const l = Math.hypot(...v); return v.map((x) => x / l); };
      const u = unit(cross(n, h));
      return [u, cross(n, u)];
    };
    const speed = () => (rnd() < .5 ? -1 : 1) * (.10 + rnd() * .28);
    for (let k = 0; k < 26; k++) {
      const [u, v] = frame();
      const from = rnd() * TAU, len = 1.2 + rnd() * 3.8, r = .86 + rnd() * .30, sp = speed(), steps = 64;
      for (let i = 0; i < steps; i++) {
        for (const t of [i / steps, (i + 1) / steps]) lines.push(...u, ...v, from + t * len, r, sp, sp > 0 ? t : 1 - t);
      }
    }
    for (let k = 0; k < 5; k++) {
      const [u, v] = frame();
      const from = rnd() * TAU, len = 1.8 + rnd() * 2.8, r = 1.03 + rnd() * .20, w = .008 + rnd() * .016, sp = speed(), steps = 84;
      const at = (t, side) => [...u, ...v, from + t * len, r + side * w, sp, sp > 0 ? t : 1 - t];
      for (let i = 0; i < steps; i++) {
        const a = i / steps, b = (i + 1) / steps;
        bands.push(...at(a, -1), ...at(a, 1), ...at(b, -1), ...at(b, -1), ...at(a, 1), ...at(b, 1));
      }
    }
    return { dots, links: new Float32Array(links), lines: new Float32Array(lines), bands: new Float32Array(bands) };
  }

  function program(gl, vert, frag) {
    const p = gl.createProgram();
    for (const [type, src] of [[gl.VERTEX_SHADER, vert], [gl.FRAGMENT_SHADER, frag]]) {
      const s = gl.createShader(type);
      gl.shaderSource(s, src);
      gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(s));
      gl.attachShader(p, s);
    }
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(p));
    const u = {};
    for (let i = 0; i < gl.getProgramParameter(p, gl.ACTIVE_UNIFORMS); i++) {
      const name = gl.getActiveUniform(p, i).name;
      u[name] = gl.getUniformLocation(p, name);
    }
    const a = {};
    for (let i = 0; i < gl.getProgramParameter(p, gl.ACTIVE_ATTRIBUTES); i++) {
      const name = gl.getActiveAttrib(p, i).name;
      a[name] = gl.getAttribLocation(p, name);
    }
    return { p, u, a };
  }

  /** Turned around y, then tipped a little towards you. */
  function rotation(y, x) {
    const cy = Math.cos(y), sy = Math.sin(y), cx = Math.cos(x), sx = Math.sin(x);
    return new Float32Array([cy, sx * sy, -cx * sy, 0, cx, sx, sy, -sx * cy, cx * cy]);
  }

  // ---- The core itself ----

  return function create(box, glCanvas, ringCanvas, { boot = true } = {}) {
    const still = matchMedia("(prefers-reduced-motion: reduce)");
    const ring = ringCanvas.getContext("2d");
    const state = {
      mode: "idle", // idle, listen, think, paused
      color: "orange",
      day: { events: [], next: null },
      level: 0, bins: null,
    };
    // What's on screen now, always on its way to where the mode wants it.
    const now = { level: 0, swirl: 0, swirlSpeed: 0, amp: .035, bright: 1, turn: .8, pulse: 0, form: boot && !still.matches ? 0 : 1, deep: [...COLORS.orange[0]], hot: [...COLORS.orange[1]] };
    let gl = null, parts = null, buffers = null, size = 0, dpr = 1, last = 0, visible = true, frame = 0, born = performance.now(), time = 0;

    function setup() {
      gl = glCanvas.getContext("webgl", { alpha: true, antialias: true, premultipliedAlpha: true, powerPreference: "low-power" });
      if (!gl) { box.classList.add("no-gl"); return; }
      const shapes = makeShapes();
      parts = { dots: program(gl, DOTS, DOT_FRAG), links: program(gl, DOTS, LINE_FRAG), arcs: program(gl, ARCS, LINE_FRAG) };
      buffers = {};
      for (const [name, data] of Object.entries(shapes)) {
        const b = gl.createBuffer();
        gl.bindBuffer(gl.ARRAY_BUFFER, b);
        gl.bufferData(gl.ARRAY_BUFFER, data, gl.STATIC_DRAW);
        buffers[name] = { b, data };
      }
      gl.enable(gl.BLEND);
      gl.blendFunc(gl.ONE, gl.ONE);
    }

    function resize() {
      const s = Math.round(box.clientWidth);
      if (!s) return;
      size = s;
      dpr = Math.min(window.devicePixelRatio || 1, 2.5);
      for (const c of [glCanvas, ringCanvas]) {
        const px = Math.round(s * dpr);
        if (c.width !== px) { c.width = px; c.height = px; }
      }
      // A new size wipes the picture, so draw it again before anyone sees it gone.
      if (time) { drawSphere(time); drawRing(time); }
      wake();
    }

    function attribs(prog, buf, layout, stride) {
      gl.bindBuffer(gl.ARRAY_BUFFER, buf.b);
      let at = 0;
      for (const [name, n] of layout) {
        const loc = prog.a[name];
        if (loc !== undefined && loc >= 0) {
          gl.enableVertexAttribArray(loc);
          gl.vertexAttribPointer(loc, n, gl.FLOAT, false, stride * 4, at * 4);
        }
        at += n;
      }
      return buf.data.length / stride;
    }

    function drawSphere(t) {
      if (!gl) return;
      gl.viewport(0, 0, glCanvas.width, glCanvas.height);
      gl.clearColor(0, 0, 0, 0);
      gl.clear(gl.COLOR_BUFFER_BIT);
      const breath = 1 + Math.sin(t * .8) * .012 + now.pulse * .05;
      const rot = rotation(t * .16 + now.turn, .32), rot2 = rotation(-t * .07 + 1.1, .18);
      const common = (prog, bright, dash) => {
        gl.useProgram(prog.p);
        gl.uniform1f(prog.u.uTime, t);
        gl.uniform1f(prog.u.uForm, now.form);
        gl.uniform1f(prog.u.uLevel, now.level + now.pulse * .5);
        gl.uniform1f(prog.u.uSwirl, now.swirl);
        gl.uniform1f(prog.u.uAmp, now.amp);
        gl.uniform1f(prog.u.uScale, .565 * breath);
        gl.uniformMatrix3fv(prog.u.uRot, false, rot);
        if (prog.u.uRot2) gl.uniformMatrix3fv(prog.u.uRot2, false, rot2);
        gl.uniform3fv(prog.u.uDeep, now.deep);
        gl.uniform3fv(prog.u.uHot, now.hot);
        gl.uniform1f(prog.u.uBright, bright * now.bright * (1 + now.pulse * .6));
        if (prog.u.uDash) gl.uniform1f(prog.u.uDash, dash);
      };
      const lineGain = dpr >= 2 ? 1 : .72;
      common(parts.links, .62 * lineGain, -1);
      gl.drawArrays(gl.LINES, 0, attribs(parts.links, buffers.links, [["aPos", 3], ["aSeed", 1]], 4));
      const arc = [["aU", 3], ["aV", 3], ["aArc", 4]];
      common(parts.arcs, 1.5 * lineGain, 0);
      gl.drawArrays(gl.LINES, 0, attribs(parts.arcs, buffers.lines, arc, 10));
      common(parts.arcs, 1.05, 120);
      gl.drawArrays(gl.TRIANGLES, 0, attribs(parts.arcs, buffers.bands, arc, 10));
      common(parts.dots, 1.25, 0);
      gl.uniform1f(parts.dots.u.uSize, dpr * Math.max(1.35, size / 190));
      gl.drawArrays(gl.POINTS, 0, attribs(parts.dots, buffers.dots, [["aPos", 3], ["aSeed", 1]], 4));
    }

    const rgb = (c, a) => `rgba(${c.map((v) => Math.round(v * 255)).join(",")},${a})`;
    const angle = (hour) => ((hour - 12) / 24) * TAU - Math.PI / 2;
    const hourOf = (d) => d.getHours() + d.getMinutes() / 60;

    function drawRing(t) {
      const small = size < 240; // while we talk: no numbers, shorter ticks
      const c = ring, mid = size / 2, R = mid - (small ? 9 : 13), scale = small ? .7 : 1;
      c.setTransform(dpr, 0, 0, dpr, 0, 0);
      c.clearRect(0, 0, size, size);
      c.lineCap = "round";
      const hour = hourOf(new Date());
      const sweep = Math.min(1, Math.max(0, now.form * 1.25 - .15)); // the ring draws itself on when it starts
      const listening = state.mode === "listen", thinking = state.mode === "think";
      const accent = COLORS[state.color][0], hot = COLORS[state.color][1];
      // While I study the ring is a timer: what's lit is the time that's left.
      const timer = state.timer && !listening && !thinking ? state.timer : null;
      const left = timer ? Math.max(0, Math.min(1, (timer.to - Date.now()) / (timer.to - timer.from))) : 0;

      for (let i = 0; i < 96; i++) {
        if (i / 96 > sweep) break;
        const h = i / 4, a = timer ? (i / 96) * TAU - Math.PI / 2 : angle(h), past = h <= hour; // a timer starts at the top
        const main = i % 24 === 0, full = i % 4 === 0;
        if (small && i % 2) continue;
        let long = (main ? 9 : full ? 6 : 3.5) * scale;
        let color = past ? rgb(accent, main ? .95 : full ? .8 : .5) : `rgba(255,255,255,${main ? .5 : full ? .28 : .15})`;
        if (listening) {
          // Each tick listens to its own part of the sound, the same on both sides.
          const k = i < 48 ? i : 95 - i;
          const v = state.bins ? state.bins[Math.floor((k / 48) * state.bins.length * .55)] / 255 : now.level;
          long = (3 + v * 20 * (.55 + .45 * Math.min(1, now.level * 3))) * scale;
          color = rgb(v > .45 ? hot : accent, .35 + v * .65);
        } else if (timer) {
          const lit = i / 96 < left;
          long = (lit ? main ? 13 : full ? 11 : 8.5 : main ? 6 : 3.5) * scale;
          color = lit ? rgb(accent, .95) : "rgba(255,255,255,.16)";
        } else if (thinking) {
          const head = ((t * .55) % 1) * 96;
          const back = (head - i + 96) % 96;
          const glow = Math.max(0, 1 - back / 34);
          long += glow * 5 * scale;
          color = rgb(glow > .7 ? hot : accent, .16 + glow * .84);
        }
        c.strokeStyle = color;
        c.lineWidth = main ? 2 : 1.4;
        c.beginPath();
        c.moveTo(mid + Math.cos(a) * (R - long), mid + Math.sin(a) * (R - long));
        c.lineTo(mid + Math.cos(a) * R, mid + Math.sin(a) * R);
        c.stroke();
      }

      if (timer) {
        const at = -Math.PI / 2 + left * TAU, x = mid + Math.cos(at) * R, y = mid + Math.sin(at) * R;
        const halo = 13 * scale, g = c.createRadialGradient(x, y, 0, x, y, halo);
        g.addColorStop(0, rgb(accent, .8));
        g.addColorStop(1, rgb(accent, 0));
        c.fillStyle = g;
        c.beginPath(); c.arc(x, y, halo, 0, TAU); c.fill();
        c.fillStyle = "#fff";
        c.beginPath(); c.arc(x, y, 3.6 * scale, 0, TAU); c.fill();
      } else if (!listening && !thinking) {
        // What's in the calendar today, outside the ticks. The next one is lit.
        c.lineWidth = small ? 3 : 4;
        for (const e of state.day.events) {
          const from = Math.max(0, e.from), to = Math.min(24, Math.max(e.from + .25, e.to));
          if (from / 24 > sweep) continue;
          c.strokeStyle = e.next ? rgb(hot, 1) : to < hour ? "rgba(255,255,255,.22)" : "rgba(255,255,255,.72)";
          c.beginPath();
          c.arc(mid, mid, R + 7 * scale, angle(from) + .012, angle(to) - .012);
          c.stroke();
        }
        // Now.
        if (sweep >= 1) {
          const a = angle(hour), x = mid + Math.cos(a) * R, y = mid + Math.sin(a) * R;
          const halo = 13 * scale, g = c.createRadialGradient(x, y, 0, x, y, halo);
          g.addColorStop(0, rgb(accent, .75));
          g.addColorStop(1, rgb(accent, 0));
          c.fillStyle = g;
          c.beginPath(); c.arc(x, y, halo, 0, TAU); c.fill();
          c.fillStyle = "#fff";
          c.beginPath(); c.arc(x, y, 3.6 * scale, 0, TAU); c.fill();
        }
        if (small) return;
        c.fillStyle = `rgba(255,255,255,${.5 * sweep})`;
        c.font = `600 ${Math.max(9.5, size / 32)}px ui-monospace, "SF Mono", Menlo, monospace`;
        c.textAlign = "center";
        c.textBaseline = "middle";
        for (const h of [6, 12, 18, 24]) {
          const a = angle(h), r = R - size / 15.5;
          c.fillText(String(h).padStart(2, "0"), mid + Math.cos(a) * r, mid + Math.sin(a) * r);
        }
      }
    }

    function step(at) {
      frame = 0;
      if (!visible || document.hidden || !size) return;
      const busy = state.mode === "listen" || state.mode === "think" || now.form < 1 || now.pulse > .02;
      // Resting: 30 pictures a second is enough and kinder to the battery.
      if (!busy && at - last < 31) { frame = requestAnimationFrame(step); return; }
      const dt = Math.min(.05, (at - last) / 1000 || .016);
      last = at;
      const t = time = still.matches ? 4 : (at - born) / 1000 + 4;
      const go = (from, to, speed) => from + (to - from) * (1 - Math.exp(-dt * speed));
      const mode = state.mode;
      now.level = go(now.level, mode === "listen" ? state.level : 0, state.level > now.level ? 18 : 7);
      now.swirlSpeed = go(now.swirlSpeed, mode === "think" ? 1.5 : 0, 2.6);
      now.swirl += now.swirlSpeed * dt;
      if (mode !== "think" && now.swirlSpeed < .05) now.swirl = go(now.swirl, Math.round(now.swirl / TAU) * TAU, 2);
      now.amp = go(now.amp, mode === "think" ? .085 : mode === "listen" ? .055 : .035, 4);
      now.bright = go(now.bright, mode === "paused" ? .45 : mode === "listen" ? 1.2 : 1, 4);
      now.pulse = go(now.pulse, 0, 3.2);
      if (now.form < 1) now.form = Math.min(1, now.form + dt / 1.7);
      const [deep, hot] = COLORS[mode === "paused" ? "grey" : state.color];
      for (let i = 0; i < 3; i++) { now.deep[i] = go(now.deep[i], deep[i], 3); now.hot[i] = go(now.hot[i], hot[i], 3); }
      box.style.setProperty("--lift", (now.level * .9 + now.pulse * .7).toFixed(3));
      drawSphere(t);
      drawRing(t);
      if (!still.matches) frame = requestAnimationFrame(step);
    }

    function wake() {
      if (!frame) frame = requestAnimationFrame(step);
    }

    try { setup(); } catch (e) { console.warn("The sphere can't be drawn here:", e.message); gl = null; box.classList.add("no-gl"); }
    // The phone can drop the drawing when it needs the memory. Start again when it's back.
    glCanvas.addEventListener("webglcontextlost", (e) => { e.preventDefault(); gl = null; });
    glCanvas.addEventListener("webglcontextrestored", () => { setup(); wake(); });
    new ResizeObserver(resize).observe(box);
    new IntersectionObserver(([e]) => { visible = e.isIntersecting; if (visible) wake(); }).observe(box);
    document.addEventListener("visibilitychange", wake);
    still.addEventListener("change", () => { now.form = 1; wake(); });
    setInterval(() => { if (still.matches) wake(); }, 60000); // the ring still has to follow the clock
    resize();

    return {
      /** idle, listen, think or paused */
      mode(m) { state.mode = m; if (m !== "listen") { state.level = 0; state.bins = null; } wake(); },
      /** How loud it is, 0 to 1, and the sound split into parts. */
      hear(level, bins) { state.level = level; state.bins = bins; },
      /** Orange on an ordinary day, green when everything is done. */
      color(c) { state.color = c; wake(); },
      /** Today's events: [{ start, end, next }] as dates. */
      day(events) {
        const today = new Date();
        const at = (d) => (d.toDateString() === today.toDateString() ? hourOf(d) : d < today ? 0 : 24);
        state.day.events = events.map((e) => ({ from: at(e.start), to: at(e.end), next: !!e.next }));
        wake();
      },
      /** Turns the ring into a timer, from and to in milliseconds. null makes it the day again. */
      timer(t) { state.timer = t; wake(); },
      /** A short flash, when something got done. */
      pulse() { now.pulse = 1; wake(); },
      get drawn() { return now.form >= 1; },
    };
  };
})();
