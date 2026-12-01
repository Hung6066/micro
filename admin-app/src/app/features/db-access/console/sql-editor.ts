import { Compartment, EditorSelection, EditorState, Extension } from "@codemirror/state";
import {
  EditorView,
  drawSelection,
  highlightActiveLine,
  highlightActiveLineGutter,
  keymap,
  lineNumbers,
  placeholder,
} from "@codemirror/view";
import { defaultKeymap, history, historyKeymap } from "@codemirror/commands";
import { bracketMatching, defaultHighlightStyle, indentOnInput, syntaxHighlighting } from "@codemirror/language";
import {
  Completion,
  CompletionContext,
  CompletionResult,
  autocompletion,
  closeBrackets,
  closeBracketsKeymap,
  completionKeymap,
} from "@codemirror/autocomplete";
import { highlightSelectionMatches, search, searchKeymap } from "@codemirror/search";
import { lintGutter, setDiagnostics } from "@codemirror/lint";
import { PostgreSQL, keywordCompletionSource, sql } from "@codemirror/lang-sql";
import { format } from "sql-formatter";
import {
  DbSchema,
  Statement,
  joinHints,
  quoteIdent,
  resolveQualifier,
  statementAt,
  tableRefs,
  findTable,
} from "./sql-text";

/** Text shown next to a masked column in completions and the schema tree. */
export const MASKED_NOTE = "🔒 masked";

/** Formats with sql-formatter (PostgreSQL dialect), keywords upper case. Returns the input when it cannot parse. */
export function formatSql(text: string): string {
  try {
    return format(text, { language: "postgresql", keywordCase: "upper", tabWidth: 2 });
  } catch {
    return text;
  }
}

/**
 * Schema-aware completion (design 17): `schema.` -> tables, `alias.` / `table.` -> its columns (with type,
 * masked marked), after `JOIN … ON` -> conditions from foreign keys, otherwise tables, schemas, the columns
 * of the tables in the statement and functions. Keywords come from the PostgreSQL keyword source.
 */
export function schemaCompletionSource(getSchema: () => DbSchema | null) {
  return (context: CompletionContext): CompletionResult | null => {
    const schema = getSchema();
    if (!schema) return null;
    const doc = context.state.doc.toString();
    const statement = statementAt(doc, context.pos);
    const sqlText = statement ? statement.text : doc;
    const before = doc.slice(statement && context.pos >= statement.from ? statement.from : 0, context.pos);

    const qualified = /("(?:[^"]|"")+"|[A-Za-z_][A-Za-z0-9_$]*)\.("?[A-Za-z0-9_$]*)$/.exec(before);
    if (qualified) {
      const qualifier = qualified[1].replace(/^"|"$/g, "");
      const from = context.pos - qualified[2].length;
      const asSchema = schema.schemas.find((s) => s.name === qualifier || s.name === qualifier.toLowerCase());
      if (asSchema) {
        return {
          from,
          options: asSchema.tables.map((t) => ({
            label: quoteIdent(t.name),
            type: t.kind === "table" ? "class" : "interface",
            detail: tableDetail(t),
          })),
          validFor: /^"?[\w$]*$/,
        };
      }
      const resolved = resolveQualifier(schema, sqlText, qualifier);
      if (!resolved) return null;
      return { from, options: columnOptions(resolved.table.columns, null), validFor: /^"?[\w$]*$/ };
    }

    const word = context.matchBefore(/[\w$]*/);
    if (!word || (word.from === word.to && !context.explicit)) return null;
    const options: Completion[] = [];

    if (/\bjoin\b[^;]*\bon\s+[\w$]*$/i.test(before)) {
      for (const hint of joinHints(schema, sqlText))
        options.push({ label: hint, type: "text", detail: "foreign key", boost: 99 });
    }
    const refs = tableRefs(sqlText);
    for (const ref of refs) {
      const resolved = findTable(schema, ref.table, ref.schema);
      if (resolved) options.push(...columnOptions(resolved.table.columns, ref.alias ?? ref.table));
    }
    for (const s of schema.schemas) {
      options.push({ label: quoteIdent(s.name), type: "namespace", detail: "schema", boost: -10 });
      for (const t of s.tables) {
        options.push({
          label: s.name === "public" ? quoteIdent(t.name) : `${quoteIdent(s.name)}.${quoteIdent(t.name)}`,
          type: t.kind === "table" ? "class" : "interface",
          detail: tableDetail(t),
        });
      }
    }
    for (const fn of schema.functions)
      options.push({ label: fn.name, type: "function", detail: `(${fn.args}) → ${fn.returns}`, apply: `${fn.name}(`, boost: -20 });
    return { from: word.from, options, validFor: /^[\w$]*$/ };
  };
}

/** Postgres reports no estimate (reltuples = -1, gateway sends null) for tables never analyzed. */
function tableDetail(t: { kind: string; row_estimate: number | null }): string {
  return t.row_estimate == null || t.row_estimate < 0
    ? t.kind
    : `${t.kind} · ~${t.row_estimate.toLocaleString("en-US")} rows`;
}

function columnOptions(columns: DbSchema["schemas"][number]["tables"][number]["columns"], owner: string | null): Completion[] {
  return columns.map((c) => ({
    label: quoteIdent(c.name),
    type: "property",
    detail: [c.type, c.pk ? "PK" : null, owner, c.masked ? MASKED_NOTE : null].filter(Boolean).join(" · "),
    info: c.masked ? `Masked by the gateway (${c.mask ?? "full"}).` : undefined,
    boost: 10,
  }));
}

export interface SqlEditorOptions {
  doc: string;
  readOnly: boolean;
  placeholderText: string;
  getSchema: () => DbSchema | null;
  onRun: () => void;
  onExplain: () => void;
  onChange: (doc: string) => void;
}

export interface SqlEditorHandle {
  view: EditorView;
  /** Selection if any, else the statement at the cursor (section 17: Ctrl/Cmd+Enter). */
  runTarget(): Statement | null;
  setDoc(doc: string): void;
  setReadOnly(readOnly: boolean): void;
  showError(from: number, message: string): void;
  clearError(): void;
  format(): void;
  insert(text: string): void;
  destroy(): void;
}

export function createSqlEditor(parent: HTMLElement, options: SqlEditorOptions): SqlEditorHandle {
  const readOnly = new Compartment();
  const readOnlyExtension = (value: boolean): Extension => [EditorState.readOnly.of(value), EditorView.editable.of(!value)];
  const view = new EditorView({
    parent,
    state: EditorState.create({
      doc: options.doc,
      extensions: [
        lineNumbers(),
        highlightActiveLineGutter(),
        history(),
        drawSelection(),
        indentOnInput(),
        bracketMatching(),
        closeBrackets(),
        highlightActiveLine(),
        highlightSelectionMatches(),
        search({ top: true }),
        lintGutter(),
        syntaxHighlighting(defaultHighlightStyle, { fallback: true }),
        sql({ dialect: PostgreSQL, upperCaseKeywords: true }),
        autocompletion({
          override: [schemaCompletionSource(options.getSchema), keywordCompletionSource(PostgreSQL, true)],
          icons: true,
        }),
        placeholder(options.placeholderText),
        keymap.of([
          { key: "Mod-Enter", preventDefault: true, run: () => (options.onRun(), true) },
          { key: "Mod-Shift-e", preventDefault: true, run: () => (options.onExplain(), true) },
          { key: "Shift-Alt-f", preventDefault: true, run: () => (handle.format(), true) },
          ...closeBracketsKeymap,
          ...completionKeymap,
          ...searchKeymap,
          ...historyKeymap,
          ...defaultKeymap,
        ]),
        readOnly.of(readOnlyExtension(options.readOnly)),
        EditorView.updateListener.of((update) => {
          // Diagnostics map through edits on their own; the console clears them on the next run.
          if (update.docChanged) options.onChange(update.state.doc.toString());
        }),
        EditorView.theme({
          "&": { height: "100%", fontSize: "0.9rem" },
          ".cm-scroller": { fontFamily: "var(--font-mono, ui-monospace, monospace)" },
        }),
      ],
    }),
  });

  // Declared after the view: the keymap closures only call it later.
  const handle: SqlEditorHandle = {
    view,
    runTarget() {
      const state = view.state;
      const selection = state.selection.main;
      if (!selection.empty) {
        const text = state.sliceDoc(selection.from, selection.to);
        const lead = text.length - text.trimStart().length;
        const trimmed = text.trim();
        return trimmed ? { from: selection.from + lead, to: selection.from + lead + trimmed.length, text: trimmed } : null;
      }
      return statementAt(state.doc.toString(), selection.head);
    },
    setDoc(doc: string) {
      view.dispatch({ changes: { from: 0, to: view.state.doc.length, insert: doc } });
    },
    setReadOnly(value: boolean) {
      view.dispatch({ effects: readOnly.reconfigure(readOnlyExtension(value)) });
    },
    showError(from: number, message: string) {
      const doc = view.state.doc;
      const start = Math.max(0, Math.min(from, doc.length));
      const word = /^[\w$."]+/.exec(doc.sliceString(start, Math.min(doc.length, start + 64)));
      const end = Math.min(doc.length, start + Math.max(1, word ? word[0].length : 1));
      view.dispatch(setDiagnostics(view.state, [{ from: start, to: end, severity: "error", message }]));
      view.dispatch({ selection: EditorSelection.cursor(start), scrollIntoView: true });
    },
    clearError() {
      view.dispatch(setDiagnostics(view.state, []));
    },
    format() {
      if (view.state.readOnly) return;
      const selection = view.state.selection.main;
      const from = selection.empty ? 0 : selection.from;
      const to = selection.empty ? view.state.doc.length : selection.to;
      const formatted = formatSql(view.state.sliceDoc(from, to));
      view.dispatch({ changes: { from, to, insert: formatted } });
    },
    insert(text: string) {
      if (view.state.readOnly) return;
      view.dispatch(view.state.replaceSelection(text));
      view.focus();
    },
    destroy() {
      view.destroy();
    },
  };
  return handle;
}
