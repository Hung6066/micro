import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  HostListener,
  NgZone,
  OnDestroy,
  OnInit,
  computed,
  forwardRef,
  inject,
  input,
  signal,
  viewChild,
} from "@angular/core";
import { ControlValueAccessor, NG_VALUE_ACCESSOR } from "@angular/forms";
import { HisHopeTranslatePipe } from "@his-hope/frontend-foundation/i18n";
import { HisHopeContentMediaAssetDto } from "@his-hope/frontend-foundation/contracts";

/** One toolbar button that runs a document.execCommand against the editing surface. */
interface ToolbarCommand {
  key: string;
  icon: string;
  command: string;
  value?: string;
  /** Reflect queryCommandState(command) as the pressed state. */
  toggles?: boolean;
}

type DialogMode = "link" | "image" | "media" | null;

/** Uploads an image and resolves to its public URL. */
export type ArticleImageUploader = (file: File) => Promise<string>;

const BLOCK_FORMATS = [
  { key: "operator.content.editor.paragraph", tag: "p" },
  { key: "operator.content.editor.heading2", tag: "h2" },
  { key: "operator.content.editor.heading3", tag: "h3" },
  { key: "operator.content.editor.heading4", tag: "h4" },
  { key: "operator.content.editor.quote", tag: "blockquote" },
  { key: "operator.content.editor.codeBlock", tag: "pre" },
];

const INLINE_COMMANDS: ToolbarCommand[] = [
  { key: "operator.content.editor.bold", icon: "format_bold", command: "bold", toggles: true },
  { key: "operator.content.editor.italic", icon: "format_italic", command: "italic", toggles: true },
  { key: "operator.content.editor.underline", icon: "format_underlined", command: "underline", toggles: true },
  { key: "operator.content.editor.strike", icon: "strikethrough_s", command: "strikeThrough", toggles: true },
  { key: "operator.content.editor.subscript", icon: "subscript", command: "subscript", toggles: true },
  { key: "operator.content.editor.superscript", icon: "superscript", command: "superscript", toggles: true },
];

const PARAGRAPH_COMMANDS: ToolbarCommand[] = [
  { key: "operator.content.editor.bulletList", icon: "format_list_bulleted", command: "insertUnorderedList", toggles: true },
  { key: "operator.content.editor.numberedList", icon: "format_list_numbered", command: "insertOrderedList", toggles: true },
  { key: "operator.content.editor.outdent", icon: "format_indent_decrease", command: "outdent" },
  { key: "operator.content.editor.indent", icon: "format_indent_increase", command: "indent" },
  { key: "operator.content.editor.alignLeft", icon: "format_align_left", command: "justifyLeft", toggles: true },
  { key: "operator.content.editor.alignCenter", icon: "format_align_center", command: "justifyCenter", toggles: true },
  { key: "operator.content.editor.alignRight", icon: "format_align_right", command: "justifyRight", toggles: true },
  { key: "operator.content.editor.alignJustify", icon: "format_align_justify", command: "justifyFull", toggles: true },
];

// What an article body may contain. Everything else is unwrapped (kept as text) or, for the
// tags in DROPPED_TAGS, removed with its content. Mirrors what the storefront renders.
const ALLOWED_TAGS = new Set([
  "p", "br", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "code",
  "strong", "b", "em", "i", "u", "s", "strike", "del", "sub", "sup", "mark", "small",
  "ul", "ol", "li", "a", "img", "figure", "figcaption", "hr", "span", "div",
  "table", "thead", "tbody", "tfoot", "tr", "th", "td", "caption",
]);
const DROPPED_TAGS = new Set([
  "script", "style", "iframe", "object", "embed", "link", "meta", "noscript", "template",
  "form", "input", "button", "select", "textarea", "svg", "math", "head", "title", "xml",
]);
const ALLOWED_ATTRS: Record<string, string[]> = {
  a: ["href", "title", "target", "rel"],
  img: ["src", "alt", "title", "width", "height", "loading"],
  td: ["colspan", "rowspan"],
  th: ["colspan", "rowspan", "scope"],
  ol: ["start"],
};
const SAFE_URL = /^(https?:|mailto:|tel:|\/|#)/i;

/**
 * Keeps an article body to safe, semantic HTML: no scripts, event handlers or javascript: URLs,
 * no Word/Docs styling. Only text-align survives from inline styles.
 */
export function sanitizeArticleHtml(html: string): string {
  const doc = new DOMParser().parseFromString(`<body>${html}</body>`, "text/html");
  cleanChildren(doc.body);
  return doc.body.innerHTML.replace(/<p><\/p>/g, "<p><br></p>").trim();
}

function cleanChildren(parent: Element): void {
  for (const node of Array.from(parent.childNodes)) {
    if (node.nodeType === Node.COMMENT_NODE) {
      node.remove();
      continue;
    }
    if (node.nodeType !== Node.ELEMENT_NODE) continue;
    const el = node as Element;
    let tag = el.tagName.toLowerCase();
    if (DROPPED_TAGS.has(tag) || tag.includes(":")) {
      el.remove();
      continue;
    }
    if (tag === "h1") {
      // The page title is the article's h1; body headings start at h2.
      tag = "h2";
      const replacement = el.ownerDocument.createElement("h2");
      while (el.firstChild) replacement.appendChild(el.firstChild);
      el.replaceWith(replacement);
      cleanElement(replacement, tag);
      continue;
    }
    if (!ALLOWED_TAGS.has(tag)) {
      cleanChildren(el);
      el.replaceWith(...Array.from(el.childNodes));
      continue;
    }
    cleanElement(el, tag);
  }
}

function cleanElement(el: Element, tag: string): void {
  const allowed = ALLOWED_ATTRS[tag] ?? [];
  const align = (el as HTMLElement).style?.textAlign;
  for (const attr of Array.from(el.attributes)) {
    const name = attr.name.toLowerCase();
    if (!allowed.includes(name)) {
      el.removeAttribute(attr.name);
      continue;
    }
    if ((name === "href" || name === "src") && !SAFE_URL.test(attr.value.trim())) {
      el.removeAttribute(attr.name);
    }
  }
  if (align && ["left", "center", "right", "justify"].includes(align)) {
    el.setAttribute("style", `text-align: ${align}`);
  }
  if (tag === "a" && el.getAttribute("target") === "_blank") {
    el.setAttribute("rel", "noopener noreferrer");
  }
  if (tag === "span" && !el.attributes.length) {
    cleanChildren(el);
    el.replaceWith(...Array.from(el.childNodes));
    return;
  }
  cleanChildren(el);
}

function escapeAttr(value: string): string {
  return value.replace(/&/g, "&amp;").replace(/"/g, "&quot;").replace(/</g, "&lt;");
}

/**
 * Rich-text editor for an article body: formatting toolbar, links, images (URL, media library
 * or upload), tables, an HTML source view and fullscreen. Bound with ngModel; the value is
 * sanitized HTML.
 */
@Component({
  selector: "app-article-html-editor",
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [HisHopeTranslatePipe],
  providers: [
    { provide: NG_VALUE_ACCESSOR, useExisting: forwardRef(() => ArticleHtmlEditorComponent), multi: true },
  ],
  template: `
    <div class="rte" [class.rte--fullscreen]="fullscreen()" [class.rte--disabled]="disabled()">
      <div class="rte__toolbar" role="toolbar" [attr.aria-label]="'operator.content.editor.toolbar' | hhTranslate">
        <div class="rte__group">
          <button type="button" (mousedown)="$event.preventDefault()" (click)="run('undo')" [disabled]="sourceMode()" [title]="'operator.content.editor.undo' | hhTranslate">
            <span class="material-icons" aria-hidden="true">undo</span>
          </button>
          <button type="button" (mousedown)="$event.preventDefault()" (click)="run('redo')" [disabled]="sourceMode()" [title]="'operator.content.editor.redo' | hhTranslate">
            <span class="material-icons" aria-hidden="true">redo</span>
          </button>
        </div>

        <div class="rte__group">
          <select
            class="rte__block"
            [value]="blockFormat()"
            [disabled]="sourceMode()"
            (change)="setBlock($any($event.target).value)"
            [title]="'operator.content.editor.blockFormat' | hhTranslate"
          >
            @for (format of blockFormats; track format.tag) {
              <option [value]="format.tag">{{ format.key | hhTranslate }}</option>
            }
          </select>
        </div>

        <div class="rte__group">
          @for (cmd of inlineCommands; track cmd.command) {
            <button
              type="button"
              (mousedown)="$event.preventDefault()"
              (click)="run(cmd.command, cmd.value)"
              [disabled]="sourceMode()"
              [class.active]="active()[cmd.command]"
              [attr.aria-pressed]="cmd.toggles ? !!active()[cmd.command] : null"
              [title]="cmd.key | hhTranslate"
            >
              <span class="material-icons" aria-hidden="true">{{ cmd.icon }}</span>
            </button>
          }
          <button type="button" (mousedown)="$event.preventDefault()" (click)="inlineCode()" [disabled]="sourceMode()" [title]="'operator.content.editor.inlineCode' | hhTranslate">
            <span class="material-icons" aria-hidden="true">code</span>
          </button>
          <button type="button" (mousedown)="$event.preventDefault()" (click)="run('removeFormat')" [disabled]="sourceMode()" [title]="'operator.content.editor.clearFormat' | hhTranslate">
            <span class="material-icons" aria-hidden="true">format_clear</span>
          </button>
        </div>

        <div class="rte__group">
          @for (cmd of paragraphCommands; track cmd.command) {
            <button
              type="button"
              (mousedown)="$event.preventDefault()"
              (click)="run(cmd.command, cmd.value)"
              [disabled]="sourceMode()"
              [class.active]="active()[cmd.command]"
              [attr.aria-pressed]="cmd.toggles ? !!active()[cmd.command] : null"
              [title]="cmd.key | hhTranslate"
            >
              <span class="material-icons" aria-hidden="true">{{ cmd.icon }}</span>
            </button>
          }
        </div>

        <div class="rte__group">
          <button type="button" (mousedown)="$event.preventDefault()" (click)="openDialog('link')" [disabled]="sourceMode()" [class.active]="dialog() === 'link'" [title]="'operator.content.editor.link' | hhTranslate">
            <span class="material-icons" aria-hidden="true">link</span>
          </button>
          <button type="button" (mousedown)="$event.preventDefault()" (click)="run('unlink')" [disabled]="sourceMode()" [title]="'operator.content.editor.unlink' | hhTranslate">
            <span class="material-icons" aria-hidden="true">link_off</span>
          </button>
          <button type="button" (mousedown)="$event.preventDefault()" (click)="openDialog('image')" [disabled]="sourceMode()" [class.active]="dialog() === 'image'" [title]="'operator.content.editor.imageUrl' | hhTranslate">
            <span class="material-icons" aria-hidden="true">image</span>
          </button>
          @if (media().length) {
            <button type="button" (mousedown)="$event.preventDefault()" (click)="openDialog('media')" [disabled]="sourceMode()" [class.active]="dialog() === 'media'" [title]="'operator.content.editor.mediaLibrary' | hhTranslate">
              <span class="material-icons" aria-hidden="true">photo_library</span>
            </button>
          }
          @if (uploader()) {
            <input #imageInput type="file" accept="image/*" hidden (change)="onImageFile($event)" />
            <button type="button" (mousedown)="$event.preventDefault()" (click)="saveSelection(); imageInput.click()" [disabled]="sourceMode() || uploading()" [title]="'operator.content.editor.uploadImage' | hhTranslate">
              <span class="material-icons" aria-hidden="true">{{ uploading() ? "hourglass_top" : "upload" }}</span>
            </button>
          }
          <button type="button" (mousedown)="$event.preventDefault()" (click)="insertTable()" [disabled]="sourceMode()" [title]="'operator.content.editor.table' | hhTranslate">
            <span class="material-icons" aria-hidden="true">table_chart</span>
          </button>
          <button type="button" (mousedown)="$event.preventDefault()" (click)="run('insertHorizontalRule')" [disabled]="sourceMode()" [title]="'operator.content.editor.divider' | hhTranslate">
            <span class="material-icons" aria-hidden="true">horizontal_rule</span>
          </button>
        </div>

        <div class="rte__group rte__group--end">
          <button type="button" (click)="toggleSource()" [class.active]="sourceMode()" [attr.aria-pressed]="sourceMode()" [title]="'operator.content.editor.source' | hhTranslate">
            <span class="material-icons" aria-hidden="true">data_object</span>
          </button>
          <button type="button" (click)="fullscreen.set(!fullscreen())" [attr.aria-pressed]="fullscreen()" [title]="(fullscreen() ? 'operator.content.editor.exitFullscreen' : 'operator.content.editor.fullscreen') | hhTranslate">
            <span class="material-icons" aria-hidden="true">{{ fullscreen() ? "fullscreen_exit" : "fullscreen" }}</span>
          </button>
        </div>
      </div>

      @if (dialog() === "link" || dialog() === "image") {
        <div class="rte__dialog">
          <input
            #dialogInput
            type="url"
            [placeholder]="(dialog() === 'link' ? 'operator.content.editor.linkPlaceholder' : 'operator.content.editor.imagePlaceholder') | hhTranslate"
            [value]="dialogUrl()"
            (input)="dialogUrl.set($any($event.target).value)"
            (keydown.enter)="$event.preventDefault(); applyDialog()"
            (keydown.escape)="closeDialog()"
          />
          @if (dialog() === "link") {
            <label class="rte__check">
              <input type="checkbox" [checked]="linkNewTab()" (change)="linkNewTab.set($any($event.target).checked)" />
              {{ "operator.content.editor.newTab" | hhTranslate }}
            </label>
          } @else {
            <input
              type="text"
              [placeholder]="'operator.content.editor.altText' | hhTranslate"
              [value]="imageAlt()"
              (input)="imageAlt.set($any($event.target).value)"
              (keydown.enter)="$event.preventDefault(); applyDialog()"
            />
          }
          <button type="button" class="rte__apply" (click)="applyDialog()">{{ "operator.content.editor.apply" | hhTranslate }}</button>
          <button type="button" (click)="closeDialog()">{{ "operator.content.editor.cancel" | hhTranslate }}</button>
        </div>
      }

      @if (dialog() === "media") {
        <div class="rte__media">
          @for (asset of imageMedia(); track asset.id) {
            <button type="button" (click)="insertImage(asset.publicUrl, asset.fileName)" [title]="asset.fileName">
              <img [src]="asset.publicUrl" [alt]="asset.fileName" loading="lazy" />
            </button>
          }
          <button type="button" class="rte__media-close" (click)="closeDialog()">{{ "operator.content.editor.cancel" | hhTranslate }}</button>
        </div>
      }

      @if (statusKey()) {
        <p class="rte__status" role="status">{{ statusKey() | hhTranslate }}</p>
      }

      <div
        #surface
        class="rte__surface"
        [hidden]="sourceMode()"
        [attr.contenteditable]="!disabled()"
        role="textbox"
        tabindex="0"
        aria-multiline="true"
        [attr.aria-label]="'operator.content.body' | hhTranslate"
        (input)="onSurfaceInput()"
        (blur)="onTouched(); saveSelection()"
        (paste)="onPaste($event)"
        (keyup)="refreshState()"
        (mouseup)="refreshState()"
      ></div>

      @if (sourceMode()) {
        <textarea
          class="rte__source"
          spellcheck="false"
          [value]="sourceHtml()"
          (input)="onSourceInput($any($event.target).value)"
          (blur)="onTouched()"
          [attr.aria-label]="'operator.content.editor.source' | hhTranslate"
        ></textarea>
      }

      <div class="rte__footer">
        <span>{{ "operator.content.editor.words" | hhTranslate }}: {{ wordCount() }}</span>
        <span>{{ "operator.content.editor.characters" | hhTranslate }}: {{ charCount() }}</span>
      </div>
    </div>
  `,
  styles: [
    `
      :host {
        display: block;
        font-weight: normal;
      }
      .rte {
        display: grid;
        border: 1px solid var(--border-default);
        border-radius: var(--radius-input, var(--radius-button));
        background: var(--surface-white);
        overflow: hidden;
      }
      .rte:focus-within {
        border-color: var(--color-primary, #1b6b3a);
      }
      .rte--fullscreen {
        position: fixed;
        inset: 0;
        z-index: 1000;
        border-radius: 0;
        grid-template-rows: auto auto auto 1fr auto;
      }
      .rte--disabled {
        opacity: 0.7;
      }
      .rte__toolbar {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-2xs, 4px);
        padding: var(--space-2xs, 4px) var(--space-xs, 6px);
        border-bottom: 1px solid var(--border-default);
        background: color-mix(in srgb, var(--surface-white) 90%, var(--color-primary-soft, #e6f2ea));
        position: sticky;
        top: 0;
        z-index: 1;
      }
      .rte__group {
        display: flex;
        align-items: center;
        gap: 2px;
        padding-right: var(--space-2xs, 4px);
        border-right: 1px solid var(--border-default);
      }
      .rte__group:last-child,
      .rte__group--end {
        border-right: 0;
      }
      .rte__group--end {
        margin-left: auto;
      }
      .rte__toolbar button {
        display: inline-flex;
        align-items: center;
        justify-content: center;
        width: 30px;
        height: 30px;
        padding: 0;
        border: 0;
        border-radius: 6px;
        background: transparent;
        color: var(--text-primary);
        cursor: pointer;
      }
      .rte__toolbar button .material-icons {
        font-size: 20px;
      }
      .rte__toolbar button:hover:not(:disabled) {
        background: var(--color-primary-soft, #e6f2ea);
      }
      .rte__toolbar button.active {
        background: var(--color-primary-soft, #e6f2ea);
        color: var(--color-primary-deep, #0f4d2a);
      }
      .rte__toolbar button:disabled {
        opacity: 0.4;
        cursor: default;
      }
      .rte__block {
        height: 30px;
        padding: 0 var(--space-xs, 6px);
        border: 1px solid var(--border-default);
        border-radius: 6px;
        background: var(--surface-white);
        color: var(--text-primary);
        font: inherit;
        font-size: 0.875rem;
      }
      .rte__dialog,
      .rte__media {
        display: flex;
        flex-wrap: wrap;
        gap: var(--space-xs, 6px);
        align-items: center;
        padding: var(--space-xs, 6px) var(--space-sm, 8px);
        border-bottom: 1px solid var(--border-default);
        background: var(--surface-white);
      }
      .rte__dialog input[type="url"],
      .rte__dialog input[type="text"] {
        flex: 1 1 180px;
        min-width: 0;
        padding: 6px 10px;
        border: 1px solid var(--border-default);
        border-radius: 6px;
        font: inherit;
      }
      .rte__dialog button,
      .rte__media-close {
        padding: 6px 12px;
        border: 1px solid var(--border-default);
        border-radius: 6px;
        background: var(--surface-white);
        color: var(--text-primary);
        font: inherit;
        cursor: pointer;
      }
      .rte__dialog .rte__apply {
        border-color: var(--color-primary, #1b6b3a);
        background: var(--color-primary, #1b6b3a);
        color: #fff;
      }
      .rte__check {
        display: inline-flex !important;
        align-items: center;
        gap: 4px;
        font-weight: normal !important;
        font-size: 0.875rem;
      }
      .rte__media {
        max-height: 220px;
        overflow: auto;
      }
      .rte__media > button:not(.rte__media-close) {
        width: 96px;
        height: 72px;
        padding: 0;
        border: 2px solid transparent;
        border-radius: 6px;
        overflow: hidden;
        cursor: pointer;
        background: none;
      }
      .rte__media > button:not(.rte__media-close):hover {
        border-color: var(--color-primary, #1b6b3a);
      }
      .rte__media img {
        width: 100%;
        height: 100%;
        object-fit: cover;
      }
      .rte__status {
        margin: 0;
        padding: 4px var(--space-sm, 8px);
        font-size: 0.8125rem;
        color: var(--color-primary-deep, #0f4d2a);
      }
      .rte__surface,
      .rte__source {
        min-height: 320px;
        max-height: 70vh;
        overflow: auto;
        padding: var(--space-md, 12px) var(--space-lg, 16px);
        border: 0;
        outline: none;
        color: var(--text-primary);
        line-height: 1.65;
      }
      .rte--fullscreen .rte__surface,
      .rte--fullscreen .rte__source {
        max-height: none;
        height: 100%;
      }
      .rte__source {
        width: 100%;
        box-sizing: border-box;
        resize: vertical;
        font-family: ui-monospace, SFMono-Regular, Consolas, monospace;
        font-size: 0.8125rem;
        background: #fbfbfa;
      }
      .rte__surface :is(h2, h3, h4) {
        margin: 1.1em 0 0.4em;
        line-height: 1.3;
      }
      .rte__surface p {
        margin: 0 0 0.75em;
      }
      .rte__surface blockquote {
        margin: 0.75em 0;
        padding: 0.25em 1em;
        border-left: 4px solid var(--color-primary, #1b6b3a);
        color: var(--text-secondary);
      }
      .rte__surface pre {
        padding: 0.75em 1em;
        border-radius: 6px;
        background: #f3f4f2;
        white-space: pre-wrap;
        font-family: ui-monospace, SFMono-Regular, Consolas, monospace;
        font-size: 0.875em;
      }
      .rte__surface code {
        padding: 0.1em 0.3em;
        border-radius: 4px;
        background: #f3f4f2;
        font-family: ui-monospace, SFMono-Regular, Consolas, monospace;
        font-size: 0.9em;
      }
      .rte__surface img {
        max-width: 100%;
        height: auto;
        border-radius: 6px;
      }
      .rte__surface a {
        color: var(--color-primary-deep, #0f4d2a);
        text-decoration: underline;
      }
      .rte__surface table {
        width: 100%;
        border-collapse: collapse;
        margin: 0.75em 0;
      }
      .rte__surface :is(td, th) {
        min-width: 48px;
        padding: 6px 8px;
        border: 1px solid var(--border-default);
        vertical-align: top;
      }
      .rte__surface th {
        background: #f3f4f2;
        text-align: left;
      }
      .rte__surface hr {
        border: 0;
        border-top: 1px solid var(--border-default);
        margin: 1.25em 0;
      }
      .rte__footer {
        display: flex;
        justify-content: flex-end;
        gap: var(--space-md, 12px);
        padding: 4px var(--space-sm, 8px);
        border-top: 1px solid var(--border-default);
        color: var(--text-secondary);
        font-size: 0.75rem;
      }
    `,
  ],
})
export class ArticleHtmlEditorComponent implements ControlValueAccessor, OnInit, OnDestroy {
  /** Uploaded media offered in the image picker. */
  readonly media = input<HisHopeContentMediaAssetDto[]>([]);
  /** When set, the toolbar can upload an image and insert it at the cursor. */
  readonly uploader = input<ArticleImageUploader | null>(null);

  readonly blockFormats = BLOCK_FORMATS;
  readonly inlineCommands = INLINE_COMMANDS;
  readonly paragraphCommands = PARAGRAPH_COMMANDS;

  readonly sourceMode = signal(false);
  readonly fullscreen = signal(false);
  readonly disabled = signal(false);
  readonly uploading = signal(false);
  readonly dialog = signal<DialogMode>(null);
  readonly dialogUrl = signal("");
  readonly imageAlt = signal("");
  readonly linkNewTab = signal(false);
  readonly statusKey = signal("");
  readonly sourceHtml = signal("");
  readonly blockFormat = signal("p");
  readonly active = signal<Record<string, boolean>>({});
  readonly text = signal("");

  readonly imageMedia = computed(() => this.media().filter((asset) => asset.contentType.startsWith("image/")));
  readonly wordCount = computed(() => {
    const words = this.text().trim().split(/\s+/).filter(Boolean);
    return words.length;
  });
  readonly charCount = computed(() => this.text().replace(/\s/g, "").length);

  private readonly surface = viewChild.required<ElementRef<HTMLDivElement>>("surface");
  private readonly dialogInput = viewChild<ElementRef<HTMLInputElement>>("dialogInput");
  private readonly zone = inject(NgZone);
  private savedRange: Range | null = null;
  private value = "";
  private onChange: (value: string) => void = () => undefined;
  onTouched: () => void = () => undefined;
  private readonly selectionListener = () => this.zone.run(() => this.refreshState());

  ngOnInit(): void {
    document.addEventListener("selectionchange", this.selectionListener);
  }

  ngOnDestroy(): void {
    document.removeEventListener("selectionchange", this.selectionListener);
  }

  writeValue(value: string | null): void {
    this.value = value ?? "";
    this.surface().nativeElement.innerHTML = this.value;
    this.sourceHtml.set(this.value);
    this.text.set(this.surface().nativeElement.innerText ?? "");
  }

  registerOnChange(fn: (value: string) => void): void {
    this.onChange = fn;
  }

  registerOnTouched(fn: () => void): void {
    this.onTouched = fn;
  }

  setDisabledState(isDisabled: boolean): void {
    this.disabled.set(isDisabled);
  }

  @HostListener("document:keydown.escape")
  onEscape(): void {
    if (this.dialog()) this.closeDialog();
    else if (this.fullscreen()) this.fullscreen.set(false);
  }

  run(command: string, value?: string): void {
    this.focusSurface();
    document.execCommand("styleWithCSS", false, "false");
    document.execCommand(command, false, value);
    this.emit();
  }

  setBlock(tag: string): void {
    this.focusSurface();
    document.execCommand("formatBlock", false, `<${tag}>`);
    this.emit();
  }

  inlineCode(): void {
    this.focusSurface();
    const selection = window.getSelection();
    const text = selection?.toString() ?? "";
    if (!text) return;
    document.execCommand("insertHTML", false, `<code>${escapeAttr(text)}</code>`);
    this.emit();
  }

  insertTable(): void {
    const cell = "<td><br></td>";
    const row = `<tr>${cell.repeat(3)}</tr>`;
    const html =
      `<table><thead><tr>${"<th><br></th>".repeat(3)}</tr></thead>` +
      `<tbody>${row.repeat(2)}</tbody></table><p><br></p>`;
    this.focusSurface();
    document.execCommand("insertHTML", false, html);
    this.emit();
  }

  openDialog(mode: Exclude<DialogMode, null>): void {
    this.saveSelection();
    this.statusKey.set("");
    if (this.dialog() === mode) {
      this.closeDialog();
      return;
    }
    this.dialog.set(mode);
    this.imageAlt.set("");
    if (mode === "link") {
      const anchor = this.selectedAnchor();
      this.dialogUrl.set(anchor?.getAttribute("href") ?? "https://");
      this.linkNewTab.set(anchor?.getAttribute("target") === "_blank");
    } else {
      this.dialogUrl.set("");
    }
    setTimeout(() => this.dialogInput()?.nativeElement.select());
  }

  closeDialog(): void {
    this.dialog.set(null);
    this.restoreSelection();
  }

  applyDialog(): void {
    const url = this.dialogUrl().trim();
    if (!SAFE_URL.test(url) || url === "https://") {
      this.statusKey.set("operator.content.editor.invalidUrl");
      return;
    }
    if (this.dialog() === "image") {
      this.insertImage(url, this.imageAlt().trim());
      return;
    }
    this.dialog.set(null);
    this.restoreSelection();
    const anchor = this.selectedAnchor();
    if (anchor) {
      anchor.setAttribute("href", url);
    } else if (window.getSelection()?.isCollapsed) {
      document.execCommand("insertHTML", false, `<a href="${escapeAttr(url)}">${escapeAttr(url)}</a>`);
    } else {
      document.execCommand("createLink", false, url);
    }
    const link = this.selectedAnchor();
    if (link) {
      if (this.linkNewTab()) {
        link.setAttribute("target", "_blank");
        link.setAttribute("rel", "noopener noreferrer");
      } else {
        link.removeAttribute("target");
        link.removeAttribute("rel");
      }
    }
    this.emit();
  }

  insertImage(url: string, alt: string): void {
    this.dialog.set(null);
    this.restoreSelection();
    document.execCommand(
      "insertHTML",
      false,
      `<img src="${escapeAttr(url)}" alt="${escapeAttr(alt)}" loading="lazy">`,
    );
    this.emit();
  }

  async onImageFile(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    const upload = this.uploader();
    input.value = "";
    if (!file || !upload) return;
    this.uploading.set(true);
    this.statusKey.set("operator.content.media.uploading");
    try {
      const url = await upload(file);
      this.statusKey.set("");
      this.insertImage(url, file.name.replace(/\.[^.]+$/, ""));
    } catch {
      this.statusKey.set("operator.content.media.error");
    } finally {
      this.uploading.set(false);
    }
  }

  toggleSource(): void {
    if (this.sourceMode()) {
      const clean = sanitizeArticleHtml(this.sourceHtml());
      this.surface().nativeElement.innerHTML = clean;
      this.sourceMode.set(false);
      this.emit();
    } else {
      this.emit();
      this.sourceHtml.set(this.formatSource(this.value));
      this.dialog.set(null);
      this.sourceMode.set(true);
    }
  }

  onSourceInput(html: string): void {
    this.sourceHtml.set(html);
    this.value = sanitizeArticleHtml(html);
    this.surface().nativeElement.innerHTML = this.value;
    this.text.set(this.surface().nativeElement.innerText ?? "");
    this.onChange(this.value);
  }

  onSurfaceInput(): void {
    this.emit();
  }

  onPaste(event: ClipboardEvent): void {
    const data = event.clipboardData;
    if (!data) return;
    event.preventDefault();
    const html = data.getData("text/html");
    if (html) {
      document.execCommand("insertHTML", false, sanitizeArticleHtml(html));
    } else {
      document.execCommand("insertText", false, data.getData("text/plain"));
    }
    this.emit();
  }

  saveSelection(): void {
    const selection = window.getSelection();
    if (selection?.rangeCount && this.surface().nativeElement.contains(selection.anchorNode)) {
      this.savedRange = selection.getRangeAt(0).cloneRange();
    }
  }

  refreshState(): void {
    if (this.sourceMode()) return;
    const selection = window.getSelection();
    if (!selection?.anchorNode || !this.surface().nativeElement.contains(selection.anchorNode)) return;
    const state: Record<string, boolean> = {};
    for (const cmd of [...INLINE_COMMANDS, ...PARAGRAPH_COMMANDS]) {
      if (cmd.toggles) state[cmd.command] = document.queryCommandState(cmd.command);
    }
    this.active.set(state);
    const block = String(document.queryCommandValue("formatBlock") || "p").toLowerCase();
    this.blockFormat.set(BLOCK_FORMATS.some((f) => f.tag === block) ? block : "p");
  }

  private emit(): void {
    const el = this.surface().nativeElement;
    this.value = sanitizeArticleHtml(el.innerHTML);
    this.text.set(el.innerText ?? "");
    this.onChange(this.value);
    this.refreshState();
  }

  private focusSurface(): void {
    const el = this.surface().nativeElement;
    if (document.activeElement !== el) {
      el.focus();
      this.restoreSelection();
    }
  }

  private restoreSelection(): void {
    const el = this.surface().nativeElement;
    el.focus();
    const selection = window.getSelection();
    if (!selection) return;
    selection.removeAllRanges();
    if (this.savedRange && el.contains(this.savedRange.startContainer)) {
      selection.addRange(this.savedRange);
    } else {
      const range = document.createRange();
      range.selectNodeContents(el);
      range.collapse(false);
      selection.addRange(range);
    }
  }

  private selectedAnchor(): HTMLAnchorElement | null {
    let node: Node | null = window.getSelection()?.anchorNode ?? null;
    const root = this.surface().nativeElement;
    while (node && node !== root) {
      if (node instanceof HTMLAnchorElement) return node;
      node = node.parentNode;
    }
    return null;
  }

  /** Puts each block element on its own line so the source view is readable. */
  private formatSource(html: string): string {
    return html
      .replace(/(<\/(?:p|h[2-6]|blockquote|pre|ul|ol|li|table|thead|tbody|tr|figure|div)>)(?!\n)/g, "$1\n")
      .replace(/(<(?:ul|ol|table|thead|tbody|tr)(?:\s[^>]*)?>)(?!\n)/g, "$1\n")
      .replace(/(<hr>|<br>(?=<\/?(?:p|li)))(?!\n)/g, "$1")
      .trim();
  }
}
