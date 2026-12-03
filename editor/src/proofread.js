// Grammar and spelling checks from Harper (harper.js), shown through CodeMirror's lint support.
// Harper runs in the browser from a WebAssembly file served next to this bundle; nothing is sent
// anywhere. The personal dictionary is stored by the server and handed in when the editor starts.
import { linter, forceLinting } from "@codemirror/lint";
import { StateEffect } from "@codemirror/state";
import { WorkerLinter, LocalLinter, SuggestionKind, createBinaryModuleFromUrl } from "harper.js";

// Served under a short name on purpose: given its original file name, harper.js first asks for a
// "slim" sibling binary that is not shipped here, and logs a 404 for it.
const WASM_URL = new URL("harper.wasm", import.meta.url).href;
const MAX_SUGGESTIONS = 5;
const SPELLING_KINDS = new Set(["Spelling", "Typo"]);

/** Asks for a fresh check although the text is the same, because the dictionary changed. */
const recheckEffect = StateEffect.define();

function recheck(view) {
  view.dispatch({ effects: recheckEffect.of(null) });
  forceLinting(view);
}

/** One Harper instance for the page: loading it is the expensive part. Null once it has failed. */
let harper;

function loadHarper() {
  harper ??= (async () => {
    // Checked up front because a missing file would otherwise leave the worker waiting forever.
    const probe = await fetch(WASM_URL, { method: "HEAD" });
    if (!probe.ok) throw new Error(`${WASM_URL} returned ${probe.status}; run "npm run build" in editor/`);
    const init = { binary: createBinaryModuleFromUrl(WASM_URL) };
    const instance = typeof Worker === "undefined" ? new LocalLinter(init) : new WorkerLinter(init);
    await instance.setup();
    return instance;
  })().catch((error) => {
    console.warn("Proofreading is off: Harper could not start.", error);
    return null;
  });
  return harper;
}

async function replaceWords(instance, words) {
  await instance.clearWords();
  if (words.length > 0) await instance.importWords(words);
}

/** `json` is Harper's own export. It is never parsed here: its hashes do not fit a JS number. */
async function replaceIgnored(instance, json) {
  await instance.clearIgnoredLints();
  if (json) await instance.importIgnoredLints(json);
}

function free(...objects) {
  for (const object of objects) {
    try {
      object.free();
    } catch {
      // Already released.
    }
  }
}

function suggestionAction(suggestion) {
  const kind = suggestion.kind();
  const text = suggestion.get_replacement_text();
  if (kind === SuggestionKind.Remove) {
    return { name: "Remove", apply: (view, from, to) => view.dispatch({ changes: { from, to } }) };
  }
  if (kind === SuggestionKind.InsertAfter) {
    return { name: `Insert “${text}”`, apply: (view, from, to) => view.dispatch({ changes: { from: to, insert: text } }) };
  }
  return { name: text, apply: (view, from, to) => view.dispatch({ changes: { from, to, insert: text } }) };
}

/**
 * The CodeMirror extension. `words` are the accepted words (app-wide and this post's) and
 * `ignored` is this post's dismissed issues. `onReady` runs once Harper has produced its first
 * result. `onAddWord(word)` and `onAllowWord(word)` store a word for the whole app or this post;
 * `onIgnore(json)` stores the post's dismissed issues after one is added.
 */
export function proofreading({ words, ignored, isActive, onReady, onAddWord, onAllowWord, onIgnore }) {
  let prepared = null;
  let announced = false;
  let held = [];

  const source = async (view) => {
    const instance = await loadHarper();
    if (!instance || !isActive()) return [];
    // Harper is shared by every draft opened in this tab, so each editor starts by replacing
    // its words and dismissed issues with the ones stored for this post.
    prepared ??= replaceWords(instance, words).then(() => replaceIgnored(instance, ignored));
    await prepared;

    const text = view.state.doc.toString();
    const lints = await instance.lint(text, { language: "markdown" });
    // The previous run's results were kept alive for their "Ignore" actions; they are stale now.
    free(...held);
    held = lints;
    const diagnostics = [];
    for (const lint of lints) {
      const span = lint.span();
      const from = span.start;
      const to = span.end;
      const kind = lint.lint_kind();
      const suggestions = lint.suggestions();
      const actions = suggestions.slice(0, MAX_SUGGESTIONS).map(suggestionAction);
      if (SPELLING_KINDS.has(kind)) {
        const word = text.slice(from, to);
        if (word.length > 0 && !/\s/.test(word)) {
          const accept = (store) => async (target) => {
            await instance.importWords([word]);
            recheck(target);
            await store(word);
          };
          actions.push({ name: "Add to dictionary", apply: accept(onAddWord) });
          actions.push({ name: "Allow in this post", apply: accept(onAllowWord) });
        }
      }
      actions.push({
        name: "Ignore",
        apply: async (target) => {
          await instance.ignoreLint(text, lint);
          recheck(target);
          await onIgnore(await instance.exportIgnoredLints());
        },
      });
      if (to <= text.length && from <= to) {
        diagnostics.push({
          from,
          to,
          severity: SPELLING_KINDS.has(kind) ? "error" : "warning",
          source: lint.lint_kind_pretty(),
          message: lint.message(),
          actions,
        });
      }
      free(span, ...suggestions);
    }

    if (!announced && isActive()) {
      announced = true;
      // Outside the lint run, which must not dispatch while it is still collecting results.
      queueMicrotask(() => isActive() && onReady());
    }
    return diagnostics;
  };

  return linter(source, {
    delay: 600,
    needsRefresh: (update) => update.transactions.some((tr) => tr.effects.some((e) => e.is(recheckEffect))),
  });
}

/** Replaces the accepted words on the running Harper instance and re-checks the document. */
export async function setWords(view, words) {
  const instance = await loadHarper();
  if (!instance) return;
  await replaceWords(instance, words);
  recheck(view);
}

/** Replaces the dismissed issues (null for none) and re-checks the document. */
export async function setIgnored(view, json) {
  const instance = await loadHarper();
  if (!instance) return;
  await replaceIgnored(instance, json);
  recheck(view);
}
