import { sanitizeArticleHtml } from "./article-html-editor.component";

describe("sanitizeArticleHtml", () => {
  it("keeps semantic formatting", () => {
    const html = '<h2>Title</h2><p><strong>a</strong> <em>b</em> <a href="https://x.vn" target="_blank">l</a></p><ul><li>1</li></ul>';
    expect(sanitizeArticleHtml(html)).toBe(
      '<h2>Title</h2><p><strong>a</strong> <em>b</em> <a href="https://x.vn" target="_blank" rel="noopener noreferrer">l</a></p><ul><li>1</li></ul>',
    );
  });

  it("removes scripts, event handlers and javascript: URLs", () => {
    const html = '<p onclick="x()">hi<script>alert(1)</script></p><a href="javascript:alert(1)">x</a><img src="x" onerror="y()">';
    const clean = sanitizeArticleHtml(html);
    expect(clean).not.toContain("script");
    expect(clean).not.toContain("onclick");
    expect(clean).not.toContain("onerror");
    expect(clean).not.toContain("javascript:");
  });

  it("strips Word styling but keeps text alignment", () => {
    const html = '<p class="MsoNormal" style="text-align: center; color: red"><span style="font-family: Calibri">x</span><o:p></o:p></p>';
    expect(sanitizeArticleHtml(html)).toBe('<p style="text-align: center">x</p>');
  });

  it("turns h1 into h2 and unwraps unknown tags", () => {
    expect(sanitizeArticleHtml("<h1>A</h1><font>b</font>")).toBe("<h2>A</h2>b");
  });
});
