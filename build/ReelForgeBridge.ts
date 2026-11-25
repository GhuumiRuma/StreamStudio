import { saveProject, requestPersistence } from './lib/db';
import { newProject } from './lib/defaults';
import { openProject } from './lib/route';
import { toast, useEditor } from './state/store';
import { importFiles } from './lib/media';
import { insertMedia } from './ui/actions';
import { clonePlain } from './lib/layout';
import { uid } from './lib/util';
import type { VideoItem } from './types';

/** Pieces of the recording to keep, in seconds of the source video (from Stream Studio's commentary tools). */
interface EditPlan {
  name?: string;
  segments?: { start: number; end: number }[];
}

declare global {
  interface Window {
    chrome?: { webview?: { postMessage(message: unknown): void } };
    streamstudioSave(requestId?: string, expectedProjectId?: string): Promise<boolean>;
    streamstudioSetInteractionEnabled(enabled: boolean): void;
    streamstudioSetPlan(plan: EditPlan | null): void;
  }
}

let pendingPlan: EditPlan | null = null;

// WebView2 supplies a native File, not a fetched copy of an hours-long recording.
const input = document.createElement('input');
input.id = 'streamstudio-recording';
input.type = 'file';
input.accept = 'video/mp4';
input.hidden = true;
document.body.append(input);
input.addEventListener('change', () => {
  const file = input.files?.[0];
  if (!file) return;
  void importRecording(file);
});

async function importRecording(file: File) {
  const plan = pendingPlan;
  pendingPlan = null;
  try {
    const currentProjectId = useEditor.getState().project?.id;
    if (!(await saveCurrentProject(currentProjectId)))
      throw new Error('The current editing project could not be saved.');
    const project = newProject(plan?.name || file.name.replace(/\.mp4$/i, ''), '16:9');
    await saveProject(project);
    void requestPersistence();
    openProject(project.id);
    await waitForProject(project.id);
    const { assets, errors } = await importFiles([file]);
    if (errors.length || !assets.some((asset) => asset.kind === 'video'))
      throw new Error('The recording could not be imported.');
    if (useEditor.getState().project?.id !== project.id)
      throw new Error('The editing project changed while the recording was importing.');
    insertMedia(assets.filter((asset) => asset.kind === 'video'), 'main', { autoAspect: true });
    if (plan?.segments) applyPlan(plan.segments);
    const imported = useEditor.getState().project;
    if (imported?.id !== project.id || !imported.main.some((item) => item.type === 'video'))
      throw new Error('The recording did not import.');
    await saveProject({ ...imported, updatedAt: Date.now() });
    window.chrome?.webview?.postMessage({ type: 'imported' });
  } catch {
    toast('The recording could not be opened. Check free space on this PC and try again.', 'error');
    window.chrome?.webview?.postMessage({ type: 'import-failed' });
  } finally {
    input.value = '';
  }
}

/**
 * Replaces the whole recording on the main track with only the pieces to keep, back to back (jump cuts). Each piece
 * is an ordinary clip, so she can trim, delete or put back any cut in the editor.
 */
function applyPlan(segments: { start: number; end: number }[]) {
  const project = useEditor.getState().project;
  const base = project?.main.find((item): item is VideoItem => item.type === 'video');
  if (!project || !base) return;
  const length = base.in + base.duration * base.speed;
  const pieces = segments
    .map((s) => ({ start: Math.max(0, s.start), end: Math.min(length, s.end) }))
    .filter((s) => Number.isFinite(s.start) && Number.isFinite(s.end) && s.end - s.start >= 0.1);
  if (!pieces.length) return;
  useEditor.getState().apply((draft) => {
    const index = draft.main.findIndex((item) => item.id === base.id);
    if (index < 0) return;
    const clips = pieces.map((piece, i) => {
      const clip = clonePlain(base);
      clip.id = i === 0 ? base.id : uid('v_');
      clip.in = piece.start;
      clip.duration = (piece.end - piece.start) / base.speed;
      if (i > 0) clip.fadeIn = 0;
      if (i < pieces.length - 1) clip.fadeOut = 0;
      delete clip.transition;
      return clip;
    });
    draft.main.splice(index, 1, ...clips);
  });
}

async function waitForProject(id: string) {
  if (useEditor.getState().project?.id === id) return;
  await new Promise<void>((resolve, reject) => {
    const unsubscribe = useEditor.subscribe((state) => {
      if (state.project?.id !== id) return;
      clearTimeout(timeout);
      unsubscribe();
      resolve();
    });
    const timeout = setTimeout(() => {
      unsubscribe();
      reject(new Error('The editing project did not open.'));
    }, 15000);
  });
}

async function saveCurrentProject(expectedProjectId?: string) {
  for (;;) {
    const project = useEditor.getState().project;
    if (!project) return expectedProjectId === undefined;
    if (expectedProjectId !== undefined && project.id !== expectedProjectId) return false;
    await saveProject({ ...project, updatedAt: Date.now() });
    if (useEditor.getState().project === project) return true;
  }
}

window.streamstudioSave = async (requestId, expectedProjectId) => {
  try {
    const saved = await saveCurrentProject(expectedProjectId);
    if (!saved) throw new Error('The editing project changed before it could be saved.');
    if (requestId) window.chrome?.webview?.postMessage({ type: 'saved', requestId });
    return saved;
  } catch {
    toast('Your editing changes could not be saved. Check free space and try again before closing.', 'error');
    if (requestId) window.chrome?.webview?.postMessage({ type: 'save-failed', requestId });
    return false;
  }
};

window.streamstudioSetInteractionEnabled = (enabled) => {
  document.body.inert = !enabled;
};

window.streamstudioSetPlan = (plan) => {
  pendingPlan = plan && (typeof plan.name === 'string' || Array.isArray(plan.segments)) ? plan : null;
};

window.chrome?.webview?.postMessage({ type: 'ready' });
