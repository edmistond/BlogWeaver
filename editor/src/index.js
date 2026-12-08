// Markdown editor for BlogWeaver. Built with `npm run build` into wwwroot/editor/editor.js,
// which is committed so the app needs neither Node nor a CDN at runtime.
import { EditorView, keymap, drawSelection, placeholder } from "@codemirror/view";
import { EditorState, EditorSelection, Compartment } from "@codemirror/state";
import { defaultKeymap, history, historyKeymap, indentWithTab } from "@codemirror/commands";
import { markdown, markdownLanguage, markdownKeymap } from "@codemirror/lang-markdown";
import { syntaxHighlighting, indentOnInput } from "@codemirror/language";
import { search, searchKeymap } from "@codemirror/search";
import { classHighlighter } from "@lezer/highlight";
import hljs from "highlight.js/lib/common";
import { proofreading, setWords, setIgnored } from "./proofread.js";
import { footnoteCommand, footnoteDialog } from "./footnotes.js";

const PUSH_DELAY_MS = 250;
const RETRY_DELAY_MS = 2000;

const bufferKey = (draftId) => `blogweaver:buffer:${draftId}`;

/** Unsaved text left behind by a dropped connection or closed tab, or null. */
export function readBuffer(draftId) {
  try {
    return JSON.parse(localStorage.getItem(bufferKey(draftId)));
  } catch {
    return null;
  }
}

export function clearBuffer(draftId) {
  localStorage.removeItem(bufferKey(draftId));
}

function renderPreview(el, html) {
  el.innerHTML = html;
  el.querySelectorAll("pre code").forEach((block) => hljs.highlightElement(block));
}

/** Wraps the selection in markers (bold, italic), or removes them if already there. */
function toggleWrap(marker) {
  return (view) => {
    view.dispatch(
      view.state.changeByRange((range) => {
        const text = view.state.sliceDoc(range.from, range.to);
        const n = marker.length;
        if (text.length >= 2 * n && text.startsWith(marker) && text.endsWith(marker)) {
          const inner = text.slice(n, -n);
          return {
            changes: { from: range.from, to: range.to, insert: inner },
            range: EditorSelection.range(range.from, range.from + inner.length),
          };
        }
        return {
          changes: { from: range.from, to: range.to, insert: marker + text + marker },
          range: range.empty
            ? EditorSelection.cursor(range.from + n)
            : EditorSelection.range(range.from, range.to + 2 * n),
        };
      }),
    );
    return true;
  };
}

function insertLink(view) {
  view.dispatch(
    view.state.changeByRange((range) => {
      const text = view.state.sliceDoc(range.from, range.to);
      const insert = `[${text}]()`;
      return {
        changes: { from: range.from, to: range.to, insert },
        range: EditorSelection.cursor(range.from + insert.length - 1),
      };
    }),
  );
  return true;
}

/**
 * Mounts the editor. `dotnet` must expose OnEditorChanged(text, seq) returning preview HTML.
 * Every change is written to localStorage straight away and pushed to the server shortly after;
 * the buffer is cleared once the server confirms it saved that same change.
 */
export function createEditor(host, preview, dotnet, options) {
  const key = bufferKey(options.draftId);
  let seq = 0;
  let timer = null;
  let silent = false;
  let destroyed = false;

  const push = async () => {
    if (destroyed) return;
    const sent = seq;
    try {
      const html = await dotnet.invokeMethodAsync("OnEditorChanged", view.state.doc.toString(), sent);
      if (sent === seq && !destroyed) renderPreview(preview, html);
    } catch {
      // Connection is down. The buffer has the text; keep trying until it comes back.
      if (!destroyed && sent === seq) timer = setTimeout(push, RETRY_DELAY_MS);
    }
  };

  const onChange = EditorView.updateListener.of((update) => {
    if (!update.docChanged || silent) return;
    seq += 1;
    try {
      localStorage.setItem(key, JSON.stringify({ text: update.state.doc.toString(), at: Date.now() }));
    } catch {
      // Storage full or unavailable; the server save still happens.
    }
    clearTimeout(timer);
    timer = setTimeout(push, PUSH_DELAY_MS);
  });

  // The browser's own spellcheck stays on until Harper is ready, then steps aside so words are
  // not underlined twice. If Harper cannot load, the browser's spellcheck simply stays.
  const nativeSpellcheck = new Compartment();
  const contentAttrs = (spellcheck) =>
    EditorView.contentAttributes.of({ spellcheck: String(spellcheck), autocapitalize: "sentences" });

  const footnotes = footnoteDialog(() => {
    if (!destroyed) view.focus();
  });

  const view = new EditorView({
    parent: host,
    state: EditorState.create({
      doc: options.text ?? "",
      extensions: [
        history(),
        drawSelection(),
        indentOnInput(),
        EditorView.lineWrapping,
        nativeSpellcheck.of(contentAttrs(true)),
        proofreading({
          words: options.words ?? [],
          ignored: options.ignoredLints ?? null,
          isActive: () => !destroyed,
          onReady: () => view.dispatch({ effects: nativeSpellcheck.reconfigure(contentAttrs(false)) }),
          onAddWord: (word) => dotnet.invokeMethodAsync("OnAddToDictionary", word),
          onAllowWord: (word) => dotnet.invokeMethodAsync("OnAllowWordInPost", word),
          onIgnore: (json) => dotnet.invokeMethodAsync("OnIgnoredLintsChanged", json),
        }),
        markdown({ base: markdownLanguage }),
        syntaxHighlighting(classHighlighter),
        search({ top: true }),
        placeholder("Start writing…"),
        keymap.of([
          { key: "Mod-b", run: toggleWrap("**") },
          { key: "Mod-i", run: toggleWrap("_") },
          { key: "Mod-k", run: insertLink },
          { key: "Mod-Alt-f", run: footnoteCommand(footnotes.ask), preventDefault: true },
          ...markdownKeymap,
          ...searchKeymap,
          ...historyKeymap,
          ...defaultKeymap,
          indentWithTab,
        ]),
        onChange,
      ],
    }),
  });

  // Keep the preview roughly alongside the text being edited.
  const scroller = view.scrollDOM;
  const previewScroller = preview.closest("[data-preview-scroll]") ?? preview;
  const syncScroll = () => {
    const range = scroller.scrollHeight - scroller.clientHeight;
    const ratio = range > 0 ? scroller.scrollTop / range : 0;
    previewScroller.scrollTop = ratio * (previewScroller.scrollHeight - previewScroller.clientHeight);
  };
  scroller.addEventListener("scroll", syncScroll, { passive: true });

  renderPreview(preview, options.html ?? "");

  return {
    /** Replaces the whole document from the server side (restore, re-import). */
    setText(text, html) {
      silent = true;
      view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: text } });
      silent = false;
      clearTimeout(timer);
      localStorage.removeItem(key);
      renderPreview(preview, html);
    },
    /** The text as it is right now, which the server may not have been sent yet. */
    getText() {
      return view.state.doc.toString();
    },
    /** Replaces the document as if typed,so it is pushed and saved like any other edit. */
    applyText(text) {
      view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: text } });
    },
    /** Replaces the words the proofreader accepts (one was removed) and re-checks. */
    setWords(words) {
      return setWords(view, words);
    },
    /** Replaces this post's dismissed issues (Harper's export, or null for none) and re-checks. */
    setIgnoredLints(json) {
      return setIgnored(view, json);
    },
    /** The server saved everything up to `savedSeq`. */
    markSaved(savedSeq) {
      if (savedSeq === seq) localStorage.removeItem(key);
    },
    focus() {
      view.focus();
    },
    destroy() {
      destroyed = true;
      clearTimeout(timer);
      scroller.removeEventListener("scroll", syncScroll);
      footnotes.destroy();
      view.destroy();
    },
  };
}
