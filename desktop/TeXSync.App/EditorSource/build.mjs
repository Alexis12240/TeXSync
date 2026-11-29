import { build } from 'esbuild';
import { copyFile } from 'node:fs/promises';

const outdir = '../Assets/Editor';
await build({
  entryPoints: {
    monaco: 'node_modules/monaco-editor/esm/vs/editor/editor.main.js',
    worker: 'node_modules/monaco-editor/esm/vs/editor/editor.worker.js',
  },
  bundle: true,
  outdir,
  format: 'iife',
  globalName: 'TeXSyncMonaco',
  minify: true,
  loader: { '.ttf': 'file' },
  legalComments: 'linked',
  assetNames: '[name]',
});
for (const file of ['LICENSE', 'ThirdPartyNotices.txt']) {
  await copyFile('node_modules/monaco-editor/' + file, outdir + '/Monaco-' + file);
}
