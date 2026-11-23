import test from 'node:test';
import assert from 'node:assert/strict';
// The guard is a TypeScript file; Node runs it by dropping the type annotations.
import { cacheNameFor, guardedAddress, installCaptionGuards } from '../../../build/ReelForgeCaptionGuards.ts';

const HOME = 'https://reelforge.streamstudio.local/assets/captions.worker-abc.js';
// Where Transformers.js keeps saved downloads unless it is told otherwise, and so where an older build saved models.
const DEFAULT_STORE = 'transformers-cache';
const TINY = 'onnx-community/whisper-tiny_timestamped';
const BASE = 'onnx-community/whisper-base_timestamped';
const TINY_VERSION = '517244293732ee2d58139af5814231b7e6830a0d';
const BASE_VERSION = '608c49e61301901684bc36cac8f74b95ff6b5a8e';
const modelFile = (model, version, file) => `https://huggingface.co/${model}/resolve/${version}/${file}`;

test('a reviewed model is always fetched at the reviewed version', () => {
  assert.equal(guardedAddress(modelFile(TINY, 'main', 'config.json'), HOME), modelFile(TINY, TINY_VERSION, 'config.json'));
  assert.equal(guardedAddress(modelFile(BASE, 'main', 'onnx/encoder_model_quantized.onnx'), HOME),
    modelFile(BASE, BASE_VERSION, 'onnx/encoder_model_quantized.onnx'));
  assert.equal(guardedAddress(modelFile(TINY, TINY_VERSION, 'tokenizer.json'), HOME), modelFile(TINY, TINY_VERSION, 'tokenizer.json'));
});

test('any other version of a reviewed model is refused', () => {
  assert.equal(guardedAddress(modelFile(TINY, BASE_VERSION, 'config.json'), HOME), null);
  assert.equal(guardedAddress(modelFile(TINY, 'refs%2Fpr%2F1', 'config.json'), HOME), null);
  assert.equal(guardedAddress(modelFile(TINY, '0'.repeat(40), 'config.json'), HOME), null);
});

test('other models and other places are refused', () => {
  const refused = [
    modelFile('onnx-community/whisper-large_timestamped', 'main', 'config.json'),
    modelFile('someone-else/whisper-tiny_timestamped', 'main', 'config.json'),
    'https://cdn.jsdelivr.net/npm/onnxruntime-web@1.22.0/dist/ort-wasm-simd-threaded.asyncify.mjs',
    `http://huggingface.co/${TINY}/resolve/main/config.json`,
    `https://huggingface.co.example.test/${TINY}/resolve/main/config.json`,
    `https://reelforge.streamstudio.local@example.test/${TINY}/resolve/main/config.json`,
    `https://huggingface.co/${TINY}/raw/main/config.json`,
    'https://example.test/model.onnx',
    'data:text/javascript,alert(1)',
  ];
  for (const address of refused) assert.equal(guardedAddress(address, HOME), null, address);
});

test('paths that try to leave the reviewed model are refused', () => {
  const refused = [
    modelFile(TINY, 'main', '../other.json'),
    modelFile(TINY, 'main', '%2e%2e/other.json'),
    modelFile(TINY, 'main', 'config.json?download=true'),
    modelFile(TINY, 'main', 'config.json#top'),
    modelFile(TINY, 'main', 'a%2Fb.json'),
    modelFile(TINY, 'main', ''),
    `https://huggingface.co/${TINY}/resolve/main/../../../evil/resolve/main/config.json`,
  ];
  for (const address of refused) assert.equal(guardedAddress(address, HOME), null, address);
});

test('the editor\'s own files are left alone', () => {
  assert.equal(guardedAddress('/assets/ort-wasm-simd-threaded.asyncify.wasm', HOME), '/assets/ort-wasm-simd-threaded.asyncify.wasm');
  assert.equal(guardedAddress('https://reelforge.streamstudio.local/assets/x.wasm', HOME), 'https://reelforge.streamstudio.local/assets/x.wasm');
  assert.equal(guardedAddress('https://reelforge.streamstudio.local:8443/assets/x.wasm', HOME), null);
});

function fakeEnvironment(wasm = { wasmPaths: { mjs: 'https://cdn.example.test/a.mjs', wasm: 'https://cdn.example.test/a.wasm' } }) {
  const requests = [];
  const env = {
    backends: { onnx: { wasm } },
    cacheKey: DEFAULT_STORE,
    fetch: async (input, init) => {
      requests.push({ input, init });
      return 'response';
    },
  };
  return { env, requests };
}

test('installing the guards stops the speech engine coming from a CDN', () => {
  const { env } = fakeEnvironment();
  installCaptionGuards(env, HOME);
  assert.equal(env.backends.onnx.wasm.wasmPaths, undefined);
});

test('installing the guards moves saved models away from the store an older build used', () => {
  const { env } = fakeEnvironment();
  installCaptionGuards(env, HOME);
  assert.notEqual(env.cacheKey, DEFAULT_STORE);
  assert.ok(env.cacheKey.includes(`${TINY}@${TINY_VERSION}`), env.cacheKey);
  assert.ok(env.cacheKey.includes(`${BASE}@${BASE_VERSION}`), env.cacheKey);

  const { env: later } = fakeEnvironment();
  installCaptionGuards(later, HOME);
  assert.equal(later.cacheKey, env.cacheKey);
});

test('the store name changes with any reviewed version, but not with the order they are listed in', () => {
  const name = cacheNameFor(new Map([[TINY, TINY_VERSION], [BASE, BASE_VERSION]]));
  assert.equal(cacheNameFor(new Map([[BASE, BASE_VERSION], [TINY, TINY_VERSION]])), name);
  assert.notEqual(cacheNameFor(new Map([[TINY, '0'.repeat(40)], [BASE, BASE_VERSION]])), name);
  assert.notEqual(cacheNameFor(new Map([[TINY, TINY_VERSION], [BASE, '0'.repeat(40)]])), name);
  assert.notEqual(cacheNameFor(new Map([[TINY, TINY_VERSION]])), name);
});

test('installing the guards redirects model requests and refuses everything else', async () => {
  const { env, requests } = fakeEnvironment();
  installCaptionGuards(env, HOME);
  const init = { headers: { Range: 'bytes=0-0' }, cache: 'no-store' };

  assert.equal(await env.fetch(modelFile(TINY, 'main', 'config.json'), init), 'response');
  assert.equal(await env.fetch(new URL(modelFile(BASE, 'main', 'config.json')), init), 'response');
  const ownFile = new URL('https://reelforge.streamstudio.local/assets/x.wasm');
  assert.equal(await env.fetch(ownFile), 'response');
  assert.deepEqual(requests, [
    { input: modelFile(TINY, TINY_VERSION, 'config.json'), init },
    { input: modelFile(BASE, BASE_VERSION, 'config.json'), init },
    { input: ownFile, init: undefined },
  ]);

  requests.length = 0;
  await assert.rejects(env.fetch('https://cdn.jsdelivr.net/npm/onnxruntime-web/dist/ort.mjs'), /built-in speech models/);
  await assert.rejects(env.fetch({ url: modelFile(TINY, 'main', 'config.json') }), /built-in speech models/);
  assert.deepEqual(requests, []);
});

test('the guards refuse to install when the CDN setting can\'t be reached', () => {
  const { env } = fakeEnvironment();
  env.backends.onnx.wasm = undefined;
  assert.throws(() => installCaptionGuards(env, HOME), /could not be set up safely/);
});
