/**
 * upi-qr.js — Offline QR Code SVG generator (ISO/IEC 18004 ECC-H 30% recovery)
 * Supports centered HENU-OS.png logo overlay by default for scannable UPI payments.
 * Zero external dependencies; works 100% offline in Electron & browser print.
 */
(function (global) {
  'use strict';

  const EXP = new Uint8Array(512);
  const LOG = new Uint8Array(256);
  (function initGF() {
    let x = 1;
    for (let i = 0; i < 255; i++) {
      EXP[i] = x;
      LOG[x] = i;
      x <<= 1;
      if (x & 0x100) x ^= 0x11d;
    }
    for (let i = 255; i < 512; i++) EXP[i] = EXP[i - 255];
  })();

  function gfMul(a, b) {
    return (a === 0 || b === 0) ? 0 : EXP[LOG[a] + LOG[b]];
  }

  function rsGeneratorPoly(ecLen) {
    let poly = [1];
    for (let i = 0; i < ecLen; i++) {
      const next = new Array(poly.length + 1).fill(0);
      for (let j = 0; j < poly.length; j++) {
        next[j] ^= poly[j];
        next[j + 1] ^= gfMul(poly[j], EXP[i]);
      }
      poly = next;
    }
    return poly;
  }

  function rsEncode(data, ecLen) {
    const gen = rsGeneratorPoly(ecLen);
    const res = new Uint8Array(data.length + ecLen);
    res.set(data);
    for (let i = 0; i < data.length; i++) {
      const coef = res[i];
      if (coef !== 0) {
        for (let j = 0; j < gen.length; j++) {
          res[i + j] ^= gfMul(gen[j], coef);
        }
      }
    }
    return res.slice(data.length);
  }

  // Versions 1..9 at ECC-H (30% error recovery):
  // [totalDataCw, g1Blocks, g1Data, g2Blocks, g2Data, ecPerBlock, alignCoords]
  const VERSIONS_H = [
    null,
    [9, 1, 9, 0, 0, 17, []],
    [16, 1, 16, 0, 0, 28, [6, 18]],
    [26, 2, 13, 0, 0, 22, [6, 22]],
    [36, 4, 9, 0, 0, 16, [6, 26]],
    [46, 2, 11, 2, 12, 22, [6, 30]],
    [60, 4, 15, 0, 0, 28, [6, 34]],
    [66, 4, 13, 1, 14, 26, [6, 22, 38]],
    [86, 4, 14, 2, 15, 26, [6, 24, 42]],
    [100, 4, 12, 4, 13, 24, [6, 26, 46]]
  ];

  function encodeDataH(text) {
    const bytes = new TextEncoder().encode(text);
    let ver = 1;
    while (ver < VERSIONS_H.length - 1 && bytes.length + 2 > VERSIONS_H[ver][0]) ver++;

    const [totalDataCw, g1B, g1D, g2B, g2D, ecLen] = VERSIONS_H[ver];
    const maxPayload = Math.min(bytes.length, totalDataCw - 2);
    const bits = [];
    const pushBits = (val, len) => {
      for (let i = len - 1; i >= 0; i--) bits.push((val >> i) & 1);
    };

    pushBits(0b0100, 4); // Byte mode
    pushBits(maxPayload, 8);
    for (let i = 0; i < maxPayload; i++) pushBits(bytes[i], 8);
    pushBits(0, 4);
    while (bits.length % 8 !== 0) bits.push(0);

    const codewords = [];
    for (let i = 0; i < bits.length; i += 8) {
      let b = 0;
      for (let j = 0; j < 8; j++) b = (b << 1) | bits[i + j];
      codewords.push(b);
    }
    const pads = [0xec, 0x11];
    let p = 0;
    while (codewords.length < totalDataCw) codewords.push(pads[p++ & 1]);

    // Split into Group 1 & Group 2 blocks and interleave
    const dataBlocks = [];
    const ecBlocks = [];
    let offset = 0;
    for (let i = 0; i < g1B; i++) {
      const blk = Uint8Array.from(codewords.slice(offset, offset + g1D));
      offset += g1D;
      dataBlocks.push(blk);
      ecBlocks.push(rsEncode(blk, ecLen));
    }
    for (let i = 0; i < g2B; i++) {
      const blk = Uint8Array.from(codewords.slice(offset, offset + g2D));
      offset += g2D;
      dataBlocks.push(blk);
      ecBlocks.push(rsEncode(blk, ecLen));
    }

    const interleaved = [];
    const maxDataLen = Math.max(g1D, g2D);
    for (let col = 0; col < maxDataLen; col++) {
      for (let b = 0; b < dataBlocks.length; b++) {
        if (col < dataBlocks[b].length) interleaved.push(dataBlocks[b][col]);
      }
    }
    for (let col = 0; col < ecLen; col++) {
      for (let b = 0; b < ecBlocks.length; b++) {
        interleaved.push(ecBlocks[b][col]);
      }
    }

    return { ver, data: Uint8Array.from(interleaved) };
  }

  function computeFormatInfoHMask0() {
    // ECC-H = 2 (binary 10), Mask = 0 (binary 000) -> 5-bit value = 16
    const d = (2 << 3) | 0;
    let rem = d << 10;
    for (let i = 4; i >= 0; i--) {
      if (rem & (1 << (i + 10))) rem ^= (0x537 << i);
    }
    return ((d << 10) | rem) ^ 0x5412;
  }

  function buildMatrix(ver, dataBytes) {
    const size = ver * 4 + 17;
    const mat = Array.from({ length: size }, () => new Int8Array(size).fill(-1));
    const isFunc = Array.from({ length: size }, () => new Uint8Array(size));

    function setMod(r, c, v, func) {
      if (r < 0 || c < 0 || r >= size || c >= size) return;
      mat[r][c] = v ? 1 : 0;
      if (func) isFunc[r][c] = 1;
    }

    function drawFinder(r0, c0) {
      for (let r = -1; r <= 7; r++) {
        for (let c = -1; c <= 7; c++) {
          const rr = r0 + r, cc = c0 + c;
          if (rr < 0 || cc < 0 || rr >= size || cc >= size) continue;
          const inOuter = r >= 0 && r <= 6 && c >= 0 && c <= 6;
          const onBorder = r === 0 || r === 6 || c === 0 || c === 6;
          const inInner = r >= 2 && r <= 4 && c >= 2 && c <= 4;
          setMod(rr, cc, inOuter && (onBorder || inInner), true);
        }
      }
    }

    drawFinder(0, 0);
    drawFinder(0, size - 7);
    drawFinder(size - 7, 0);

    for (let i = 8; i < size - 8; i++) {
      setMod(6, i, i % 2 === 0, true);
      setMod(i, 6, i % 2 === 0, true);
    }

    const align = VERSIONS_H[ver][6];
    for (let i = 0; i < align.length; i++) {
      for (let j = 0; j < align.length; j++) {
        const cr = align[i], cc = align[j];
        if ((cr <= 8 && cc <= 8) || (cr <= 8 && cc >= size - 8) || (cr >= size - 8 && cc <= 8)) continue;
        for (let r = -2; r <= 2; r++) {
          for (let c = -2; c <= 2; c++) {
            const dark = Math.abs(r) === 2 || Math.abs(c) === 2 || (r === 0 && c === 0);
            setMod(cr + r, cc + c, dark, true);
          }
        }
      }
    }

    // Reserve Version Info for ver >= 7 (18 bits: BCH(18,6) with 0x1f25)
    if (ver >= 7) {
      let rem = ver << 12;
      for (let i = 5; i >= 0; i--) {
        if (rem & (1 << (i + 12))) rem ^= (0x1f25 << i);
      }
      const vBits = (ver << 12) | rem;
      for (let i = 0; i < 18; i++) {
        const bit = (vBits >> i) & 1;
        const r = Math.floor(i / 3);
        const c = size - 11 + (i % 3);
        setMod(r, c, bit, true);
        setMod(c, r, bit, true);
      }
    }

    setMod(size - 8, 8, 1, true);
    for (let i = 0; i < 9; i++) {
      if (i !== 6) { isFunc[8][i] = 1; isFunc[i][8] = 1; }
    }
    for (let i = 0; i < 8; i++) {
      isFunc[8][size - 1 - i] = 1;
      isFunc[size - 1 - i][8] = 1;
    }

    let bitIdx = 0;
    const totalBits = dataBytes.length * 8;
    let up = true;
    for (let col = size - 1; col > 0; col -= 2) {
      if (col === 6) col--;
      for (let i = 0; i < size; i++) {
        const r = up ? size - 1 - i : i;
        for (let dc = 0; dc < 2; dc++) {
          const c = col - dc;
          if (!isFunc[r][c]) {
            let bit = 0;
            if (bitIdx < totalBits) {
              bit = (dataBytes[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1;
              bitIdx++;
            }
            if ((r + c) % 2 === 0) bit ^= 1;
            mat[r][c] = bit;
          }
        }
      }
      up = !up;
    }

    const fmt = computeFormatInfoHMask0();
    for (let i = 0; i < 15; i++) {
      const bit = (fmt >> i) & 1;
      if (i < 6) mat[i][8] = bit;
      else if (i < 8) mat[i + 1][8] = bit;
      else mat[size - 15 + i][8] = bit;

      if (i < 8) mat[8][size - 1 - i] = bit;
      else if (i < 9) mat[8][15 - i] = bit;
      else mat[8][14 - i] = bit;
    }

    return mat;
  }

  function toSvg(text, options) {
    if (!text) return '';
    const opts = options || {};
    const showLogo = opts.showLogo !== false; // HENU-OS.png logo enabled by default
    const logoUrl = opts.logoUrl || '../../../HENU-OS.png';

    const { ver, data } = encodeDataH(text);
    const mat = buildMatrix(ver, data);
    const n = mat.length;
    const quiet = 2;
    const dim = n + quiet * 2;
    let d = '';
    for (let r = 0; r < n; r++) {
      for (let c = 0; c < n; c++) {
        if (mat[r][c] === 1) d += `M${c + quiet},${r + quiet}h1v1h-1z`;
      }
    }

    const svg = `<svg viewBox="0 0 ${dim} ${dim}" xmlns="http://www.w3.org/2000/svg" shape-rendering="crispEdges"><rect width="${dim}" height="${dim}" fill="#ffffff"/><path d="${d}" fill="#0f172a"/></svg>`;
    if (!showLogo) return svg;

    return `<div style="position:relative;width:100%;height:100%;display:inline-flex;align-items:center;justify-content:center;">
      ${svg}
      <div style="position:absolute;width:27%;height:27%;background:#ffffff;border-radius:4px;padding:2px;box-shadow:0 0 0 1px rgba(15,23,42,0.12);display:flex;align-items:center;justify-content:center;">
        <img src="${logoUrl}" alt="HENU" style="width:100%;height:100%;object-fit:contain;border-radius:2px;" onerror="this.parentElement.style.display='none'">
      </div>
    </div>`;
  }

  global.HenuUpiQr = { toSvg };
})(window);
