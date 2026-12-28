// Renders the full-bleed 3D app icon masters in shared/branding from app-icon-3d.frag.
// shared/app_icons.py then cuts every macOS and Windows icon from these masters.
//
// Requires Node and Microsoft Edge. From the repo root:
//   npm install --no-save --prefix shared/branding playwright-core
//   node shared/branding/render-3d-icon.mjs
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { chromium } from 'playwright-core';

const here = path.dirname(fileURLToPath(import.meta.url));
const SIZE = 2048;
// Frontal pose with a soft gloss band; framing just past 1 keeps the bevel's antialiasing inside the canvas.
const pose = { tilt: [0, 0, 0, 0.35], framing: 1.005 };
const channels = {
  'app-icon-3d.png': {
    dyeLow: [0.086, 0.431, 0.945], // #166EF1
    dyeHigh: [0.243, 0.612, 0.996], // #3E9CFE
    accent: [0.12, 0.31, 0.92],
    strip: [0.48, 0.38, 1.0],
  },
  // Insiders green, matching the darker macOS nightly green (#31AD84 -> #27B67C).
  'app-icon-3d-insiders.png': {
    dyeLow: [0.192, 0.678, 0.518],
    dyeHigh: [0.153, 0.714, 0.486],
    accent: [0.06, 0.48, 0.32],
    strip: [0.3, 0.85, 0.65],
  },
};

const quad = `#version 300 es
out vec2 uv;
void main() {
  uv = vec2(gl_VertexID & 1, gl_VertexID >> 1);
  gl_Position = vec4(uv * 2. - 1., 0., 1.);
}`;
const frag = fs.readFileSync(path.join(here, 'app-icon-3d.frag'), 'utf8').replace(/^(\/\/.*\n)+/, '');

const browser = await chromium.launch({ channel: 'msedge' });
try {
  const page = await browser.newPage();
  const images = await page.evaluate(
    async ({ quad, frag, SIZE, pose, channels }) => {
      const canvas = new OffscreenCanvas(SIZE, SIZE);
      const gl = canvas.getContext('webgl2', { premultipliedAlpha: true, preserveDrawingBuffer: true, antialias: false });
      if (!gl) throw new Error('WebGL 2 is required.');
      const program = gl.createProgram();
      for (const [type, code] of [[gl.VERTEX_SHADER, quad], [gl.FRAGMENT_SHADER, frag]]) {
        const shader = gl.createShader(type);
        gl.shaderSource(shader, code);
        gl.compileShader(shader);
        if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(shader));
        gl.attachShader(program, shader);
      }
      gl.linkProgram(program);
      if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(program));
      gl.useProgram(program);
      const set = (name, value) => {
        const location = gl.getUniformLocation(program, name);
        if (typeof value === 'number') gl.uniform1f(location, value);
        else gl[`uniform${value.length}fv`](location, value);
      };
      const out = {};
      for (const [name, palette] of Object.entries(channels)) {
        gl.viewport(0, 0, SIZE, SIZE);
        gl.clearColor(0, 0, 0, 0);
        gl.clear(gl.COLOR_BUFFER_BIT);
        set('pose', [0, 0, 0, 1]);
        set('tilt', pose.tilt);
        set('framing', pose.framing);
        for (const [key, value] of Object.entries(palette)) set(key, value);
        gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
        const blob = await canvas.convertToBlob({ type: 'image/png' });
        out[name] = await new Promise((resolve) => {
          const reader = new FileReader();
          reader.onload = () => resolve(reader.result);
          reader.readAsDataURL(blob);
        });
      }
      return out;
    },
    { quad, frag, SIZE, pose, channels }
  );
  for (const [name, url] of Object.entries(images)) {
    fs.writeFileSync(path.join(here, name), Buffer.from(url.split(',')[1], 'base64'));
    console.log(`wrote shared/branding/${name}`);
  }
} finally {
  await browser.close();
}
