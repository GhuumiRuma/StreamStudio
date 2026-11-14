import { saveProject, requestPersistence } from './lib/db';
import { newProject } from './lib/defaults';
import { openProject } from './lib/route';
import { flushSave, toast, useEditor } from './state/store';
import { importAndInsert } from './ui/actions';

declare global {
  interface Window {
    chrome?: { webview?: { postMessage(message: unknown): void } };
    streamstudioSave(): Promise<boolean>;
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
    flushSave();
    const project = newProject(file.name.replace(/\.mp4$/i, ''), '16:9');
    await saveProject(project);
    void requestPersistence();
    openProject(project.id);
    await waitForProject(project.id);
    await importAndInsert([file], 'main', { autoAspect: true });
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

window.streamstudioSave = async () => {
  try {
    flushSave();
    const project = useEditor.getState().project;
    if (project) await saveProject({ ...project, updatedAt: Date.now() });
    window.chrome?.webview?.postMessage({ type: 'saved' });
    return true;
  } catch {
    toast('Your editing changes could not be saved. Check free space and try again before closing.', 'error');
    window.chrome?.webview?.postMessage({ type: 'save-failed' });
    return false;
  }
};

window.chrome?.webview?.postMessage({ type: 'ready' });
