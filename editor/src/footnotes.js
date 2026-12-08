// Add or edit a footnote from where you are writing. One key does both: on (or touching) an
// existing [^n] it opens that footnote's text; anywhere else it adds the next number at the cursor.
// The text goes at the end of the draft, one blank line after what is there. Numbers are not
// reordered here; the Tools panel's "Renumber footnotes" does that.

const DEF_START = /^ {0,3}\[\^([^\]\s]+)\]:/;
const REF = /\[\^([^\]\s]+)\]/g;
const FENCE = /^\s*(`{3,}|~{3,})/;

const sameLabel = (a, b) => a.toLowerCase() === b.toLowerCase();
const isBlank = (text) => text.trim() === "";
const isIndented = (text) => text.startsWith("    ") || text.startsWith("\t");

/** Every line with whether it is inside a code fence, matching the server's renumbering. */
function* scanLines(doc) {
  let fence = null;
  for (let n = 1; n <= doc.lines; n++) {
    const line = doc.line(n);
    const m = FENCE.exec(line.text);
    let code = fence !== null;
    if (fence !== null) {
      const marker = m ? m[1] : "";
      if (marker.length >= fence.length && marker[0] === fence[0] && line.text.trim().length === marker.length) fence = null;
    } else if (m) {
      fence = m[1];
      code = true;
    }
    yield { line, code };
  }
}

/** The line's text with inline code blanked out, so offsets still line up. */
function maskInlineCode(text) {
  return text.replace(/(`+)[\s\S]*?\1/g, (s) => " ".repeat(s.length));
}

/** Footnote references on a line: { label, from, to } relative to the line, escaped ones skipped. */
function refsIn(text) {
  const masked = maskInlineCode(text);
  const refs = [];
  for (const m of masked.matchAll(REF)) {
    if (m.index > 0 && masked[m.index - 1] === "\\") continue;
    refs.push({ label: m[1], from: m.index, to: m.index + m[0].length });
  }
  return refs;
}

function nextNumber(doc) {
  let max = 0;
  for (const { line, code } of scanLines(doc)) {
    if (code) continue;
    for (const r of refsIn(line.text)) {
      if (/^\d+$/.test(r.label)) max = Math.max(max, Number(r.label));
    }
  }
  return max + 1;
}

/**
 * The reference the cursor is in or touching. Two side by side ([^1][^2]) share an edge: a cursor
 * strictly inside one picks that one, and a cursor on the shared edge picks the left one, the
 * footnote just written.
 */
function referenceAt(doc, pos) {
  const target = doc.lineAt(pos);
  for (const { line, code } of scanLines(doc)) {
    if (line.number < target.number) continue;
    if (code) return null;
    const at = pos - line.from;
    const touching = refsIn(line.text).filter((r) => r.from <= at && at <= r.to);
    const pick = touching.find((r) => r.from < at && at < r.to) ?? touching.find((r) => r.to === at) ?? touching[0];
    return pick ?? null;
  }
  return null;
}

/** A footnote's text: { from, to, marker, text }, covering continuation lines, or null. */
function findDefinition(doc, label) {
  const lines = [...scanLines(doc)];
  for (let i = 0; i < lines.length; i++) {
    const { line, code } = lines[i];
    const m = code ? null : DEF_START.exec(line.text);
    if (!m || !sameLabel(m[1], label)) continue;

    let last = i;
    for (let j = i + 1; j < lines.length; j++) {
      const text = lines[j].line.text;
      if (isBlank(text)) {
        // A blank line belongs to the footnote only if indented text follows it.
        const next = lines.slice(j + 1).find((l) => !isBlank(l.line.text));
        if (next && isIndented(next.line.text)) continue;
        break;
      }
      const lazy = !lines[j].code && !isBlank(lines[last].line.text) && last === j - 1
        && !text.startsWith("#") && !DEF_START.test(text) && !FENCE.test(text);
      if (isIndented(text) || lazy) last = j;
      else break;
    }

    const body = [line.text.slice(m[0].length).trimStart()];
    for (let j = i + 1; j <= last; j++) body.push(lines[j].line.text.replace(/^( {1,4}|\t)/, ""));
    return { from: line.from, to: lines[last].line.to, marker: m[0], text: body.join("\n").trimEnd() };
  }
  return null;
}

/** Footnote text as markdown: lines after the first indented so they stay part of it. */
function formatDefinition(marker, text) {
  const [first, ...rest] = text.trim().split(/\r?\n/);
  return [`${marker} ${first}`.trimEnd(), ...rest.map((l) => (isBlank(l) ? "" : "    " + l))].join("\n");
}

/** Changes that add a footnote's text at the end, one blank line after the last content. */
function appendDefinition(doc, definition, insertMarkerAt = null, marker = "") {
  const all = doc.toString();
  const contentEnd = all.trimEnd().length;
  const trailingNewline = all.length > contentEnd && all.endsWith("\n") ? "\n" : "";
  const tail = "\n\n" + definition + trailingNewline;
  if (insertMarkerAt === null) return [{ from: contentEnd, to: doc.length, insert: tail }];
  // A marker typed into the trailing blank space: it becomes the last content.
  if (insertMarkerAt >= contentEnd) return [{ from: insertMarkerAt, to: doc.length, insert: marker + tail }];
  return [
    { from: insertMarkerAt, insert: marker },
    { from: contentEnd, to: doc.length, insert: tail },
  ];
}

/** The keyboard command. `ask({ title, text })` resolves to the entered text, or null if cancelled. */
export function footnoteCommand(ask) {
  return (view) => {
    const pos = view.state.selection.main.head;
    const ref = referenceAt(view.state.doc, pos);

    if (ref) {
      const existing = findDefinition(view.state.doc, ref.label);
      ask({ title: `Footnote [^${ref.label}]`, text: existing?.text ?? "" }).then((text) => {
        if (text === null) return;
        const doc = view.state.doc;
        const current = findDefinition(doc, ref.label);
        const changes = current
          ? [{ from: current.from, to: current.to, insert: formatDefinition(current.marker, text) }]
          : appendDefinition(doc, formatDefinition(`[^${ref.label}]:`, text));
        view.dispatch({ changes, userEvent: "input" });
      });
      return true;
    }

    ask({ title: `New footnote [^${nextNumber(view.state.doc)}]`, text: "" }).then((text) => {
      if (text === null) return;
      const doc = view.state.doc;
      const at = Math.min(pos, doc.length);
      const n = nextNumber(doc);
      const marker = `[^${n}]`;
      view.dispatch({
        changes: appendDefinition(doc, formatDefinition(`${marker}:`, text), at, marker),
        selection: { anchor: at + marker.length },
        userEvent: "input",
      });
    });
    return true;
  };
}

/**
 * A modal for typing footnote text. Enter saves, Shift+Enter starts a new line, Escape cancels.
 * Returns { ask, destroy }; focus goes back to `onClose` when it closes.
 */
export function footnoteDialog(onClose) {
  const dialog = document.createElement("dialog");
  dialog.className = "footnote-dialog";
  dialog.innerHTML = `
    <form method="dialog">
      <h2></h2>
      <textarea rows="4" spellcheck="true" autocapitalize="sentences" aria-label="Footnote text"></textarea>
      <p class="hint">Enter to save · Shift+Enter for a new line · Esc to cancel</p>
      <div class="footnote-dialog-actions">
        <button type="button" class="button" value="cancel">Cancel</button>
        <button type="submit" class="button primary" value="save">Save</button>
      </div>
    </form>`;
  document.body.appendChild(dialog);

  const title = dialog.querySelector("h2");
  const input = dialog.querySelector("textarea");
  const save = dialog.querySelector('button[value="save"]');
  let resolve = null;

  const finish = (value) => {
    if (!resolve) return;
    const r = resolve;
    resolve = null;
    if (dialog.open) dialog.close();
    r(value);
    onClose();
  };

  const updateSave = () => { save.disabled = isBlank(input.value); };
  input.addEventListener("input", updateSave);
  input.addEventListener("keydown", (e) => {
    if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
      e.preventDefault();
      if (!isBlank(input.value)) finish(input.value);
    }
  });
  dialog.querySelector("form").addEventListener("submit", (e) => {
    e.preventDefault();
    if (!isBlank(input.value)) finish(input.value);
  });
  dialog.querySelector('button[value="cancel"]').addEventListener("click", () => finish(null));
  dialog.addEventListener("cancel", (e) => { e.preventDefault(); finish(null); });
  // A click on the backdrop lands on the dialog itself.
  dialog.addEventListener("click", (e) => { if (e.target === dialog) finish(null); });

  return {
    ask({ title: heading, text }) {
      if (resolve) return Promise.resolve(null);
      title.textContent = heading;
      input.value = text;
      updateSave();
      return new Promise((r) => {
        resolve = r;
        dialog.showModal();
        input.focus();
        input.setSelectionRange(input.value.length, input.value.length);
      });
    },
    destroy() {
      finish(null);
      dialog.remove();
    },
  };
}
