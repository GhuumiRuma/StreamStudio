import { saveProject, requestPersistence } from './lib/db';
import { newProject } from './lib/defaults';
import { openProject } from './lib/route';
import { toast, useEditor } from './state/store';
import { importFiles } from './lib/media';
import { insertMedia } from './ui/actions';

declare global {
  interface Window {
    chrome?: { webview?: { postMessage(message: unknown): void } };
    streamstudioSave(requestId?: string, expectedProjectId?: string): Promise<boolean>;
    streamstudioSetInteractionEnabled(enabled: boolean): void;
  }
}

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
  try {
    const currentProjectId = useEditor.getState().project?.id;
    if (!(await saveCurrentProject(currentProjectId)))
      throw new Error('The current editing project could not be saved.');
    const project = newProject(file.name.replace(/\.mp4$/i, ''), '16:9');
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

window.chrome?.webview?.postMessage({ type: 'ready' });
