// Added to ReelForge's captions engine by build\reelforge.ps1; it isn't part of the editor's own source.

/** The only speech models captions may use, each fixed to the version that was reviewed. */
const REVIEWED_MODELS = new Map<string, string>([
  ['onnx-community/whisper-tiny_timestamped', '517244293732ee2d58139af5814231b7e6830a0d'],
  ['onnx-community/whisper-base_timestamped', '608c49e61301901684bc36cac8f74b95ff6b5a8e'],
]);

const MODEL_FILE = /^https:\/\/huggingface\.co\/([\w.-]+\/[\w.-]+)\/resolve\/([\w.-]+)\/([\w.-]+(?:\/[\w.-]+)*)$/;

/** Where a request should really go: the editor's own files as they are, a reviewed model's files at the reviewed version, and nothing else. */
export function guardedAddress(address: string, home: string): string | null {
  let target: URL;
  try {
    target = new URL(address, home);
    if (target.origin === new URL(home).origin) return address;
  } catch {
    return null;
  }
  // The parsed address is already tidied, so "..", odd escapes and extra parts can't get past this pattern.
  const match = MODEL_FILE.exec(target.href);
  if (!match) return null;
  const [, model, version, file] = match;
  const reviewed = REVIEWED_MODELS.get(model);
  if (!reviewed || (version !== 'main' && version !== reviewed)) return null;
  return `https://huggingface.co/${model}/resolve/${reviewed}/${file}`;
}

/**
 * The engine looks in its saved downloads before it fetches anything, and saves each file under the address of the
 * moving "main" branch. Naming the saved downloads after the reviewed versions means files saved by an earlier build,
 * or for any other version, are never picked up, while the name stays the same from run to run so a downloaded
 * model still loads offline.
 */
export function cacheNameFor(models: ReadonlyMap<string, string>): string {
  return `streamstudio-captions:${[...models].map(([model, version]) => `${model}@${version}`).sort().join(',')}`;
}

interface CaptionsEnvironment {
  fetch: (input: string | URL, init?: any) => Promise<any>;
  cacheKey: string;
  backends: { onnx: { wasm?: { wasmPaths?: unknown } } };
}

/**
 * Left alone, the captions engine fetches its speech engine from a public CDN and takes each speech model from
 * its host's moving "main" branch. This keeps the engine bundled with the editor and fetches only the reviewed
 * version of the two models. Requests are redirected rather than given a version option, so downloaded files stay
 * stored under the names the engine looks for and captions keep working offline once a model is downloaded. Those
 * downloads are kept in a store named after the reviewed versions, so models an earlier build saved from the moving
 * branch are never reused.
 */
export function installCaptionGuards(env: CaptionsEnvironment, home: string = self.location.href): void {
  const wasm = env.backends.onnx.wasm;
  if (!wasm) throw new Error('Captions could not be set up safely.');
  wasm.wasmPaths = undefined;
  env.cacheKey = cacheNameFor(REVIEWED_MODELS);
  const download = env.fetch;
  env.fetch = (input, init) => {
    const address = typeof input === 'string' ? input : input instanceof URL ? input.href : null;
    const target = address === null ? null : guardedAddress(address, home);
    if (target === null) return Promise.reject(new Error('Captions can only use the editor and its built-in speech models.'));
    return download(target === address ? input : target, init);
  };
}
