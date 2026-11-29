(() => {
    const { editor, languages, KeyMod, KeyCode, Range } = TeXSyncMonaco;
    const host = window.chrome.webview;
    self.MonacoEnvironment = { getWorker: () => new Worker('./worker.js') };

    languages.register({ id: 'latex', extensions: ['.tex'], aliases: ['LaTeX'] });
    languages.setMonarchTokensProvider('latex', {
        tokenizer: {
            root: [
                [/%.*$/, 'comment'],
                [/\\(?:begin|end)(?=\{)/, 'keyword'],
                [/\\(?:documentclass|usepackage|(?:sub)*section|chapter|caption|includegraphics|cite|ref|label)\b/, 'keyword'],
                [/\\(?:[a-zA-Z@]+|.)/, 'tag'],
                [/[[\]{}()]/, '@brackets'],
                [/\${1,2}|[&#_^]/, 'operator'],
                [/\b\d+(?:\.\d+)?\b/, 'number'],
            ],
        },
    });
    languages.setLanguageConfiguration('latex', {
        comments: { lineComment: '%' },
        brackets: [['{', '}'], ['[', ']'], ['(', ')']],
        autoClosingPairs: ['{}', '[]', '()', '$$'].map(pair => ({ open: pair[0], close: pair[1] })),
        surroundingPairs: ['{}', '[]', '()', '$$'].map(pair => ({ open: pair[0], close: pair[1] })),
    });
    const commands = [
        ['frac', 'frac{${1:numerador}}{${2:denominador}}'],
        ['sqrt', 'sqrt{${1:expresión}}'],
        ['text', 'text{${1:texto}}'],
        ['alpha', 'alpha'], ['beta', 'beta'], ['theta', 'theta'], ['pi', 'pi'],
        ['sum', 'sum'], ['int', 'int'], ['cdot', 'cdot'], ['times', 'times'],
        ['leq', 'leq'], ['geq', 'geq'], ['neq', 'neq'],
    ];
    languages.registerCompletionItemProvider('latex', {
        triggerCharacters: ['\\'],
        provideCompletionItems(model, position) {
            const text = model.getLineContent(position.lineNumber).slice(0, position.column - 1);
            const command = /(?:^|[^\\])\\([a-zA-Z]*)$/.exec(text);
            if (!command) return { suggestions: [] };
            const range = new Range(position.lineNumber, position.column - command[1].length - 1,
                position.lineNumber, position.column);
            return {
                suggestions: commands.map(([name, snippet]) => ({
                    label: '\\' + name, kind: languages.CompletionItemKind.Function,
                    insertText: '\\\\' + snippet, range,
                    insertTextRules: languages.CompletionItemInsertTextRule.InsertAsSnippet,
                })),
            };
        },
    });
    languages.registerFoldingRangeProvider('latex', {
        provideFoldingRanges(model) {
            const stack = [];
            const ranges = [];
            for (let line = 1; line <= model.getLineCount(); line++) {
                const match = /^\s*\\(begin|end)\{([^}]+)\}/.exec(model.getLineContent(line));
                if (match?.[1] === 'begin') stack.push({ name: match[2], line });
                if (match?.[1] === 'end' && stack.at(-1)?.name === match[2]) {
                    const start = stack.pop().line;
                    if (line > start) ranges.push({ start, end: line });
                }
            }
            return ranges;
        },
    });

    const container = document.getElementById('editor');
    const view = editor.create(container, {
        language: 'latex', value: '', readOnly: true, ariaLabel: 'Código LaTeX',
        automaticLayout: true, tabSize: 2, minimap: { enabled: false },
        scrollBeyondLastLine: false, mouseWheelZoom: true, bracketPairColorization: { enabled: true },
    });
    let generation = 0;
    let projecting = false;
    const send = (kind, properties = {}) => host.postMessage({ kind, generation, ...properties });
    view.onDidChangeModelContent(() => {
        if (!projecting) send('edit', { source: view.getValue() });
    });
    view.onDidChangeCursorPosition(({ position }) => send('position', position));
    view.addCommand(KeyMod.CtrlCmd | KeyCode.KeyS, () => send('save'));
    host.addEventListener('message', ({ data }) => {
        switch (data.kind) {
            case 'source':
                generation = data.generation;
                if (view.getValue() !== data.source) {
                    projecting = true;
                    try { view.setValue(data.source); } finally { projecting = false; }
                }
                break;
            case 'options':
                editor.setTheme(data.dark ? 'vs-dark' : 'vs');
                view.updateOptions({ fontFamily: data.font, fontSize: data.size, readOnly: data.readOnly });
                break;
            case 'reveal': {
                const model = view.getModel();
                const location = model.findMatches('{' + data.path + '}', false, false, true, null, false, 1)[0];
                if (!location) break;
                const line = location.range.startLineNumber;
                const range = new Range(line, 1, line, model.getLineMaxColumn(line));
                view.setSelection(range);
                view.revealRangeInCenter(range);
                view.focus();
                break;
            }
        }
    });
    new ResizeObserver(() => {
        view.updateOptions({ minimap: { enabled: container.clientWidth >= 640 } });
    }).observe(container);
    send('ready');
})();
