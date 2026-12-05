// Finds form controls that render with the browser's default look (13.33px font, inset/outset
// border, native file picker) on every route of a signed-in Angular app, including each lazy tab.
//
// Usage: sign in to the app (e.g. https://operator.nacoms.com.vn), open DevTools > Console,
// paste this file, then run:
//   await uiAudit(["dashboard", "procurement", "orders", ...])
// It navigates with the Angular router (no reload), clicks every [role=tab] on each page, and
// returns { route: ["<control> \"<label>\" in <component> — <reason>", ...] } for routes with issues.
// Controls inside dialogs/forms that only open on a click are not visited.
// Results are also kept in sessionStorage.uiAudit, in case a route reloads the page.
window.uiAudit = async (routes, { settleMs = 2000, tabMs = 1200 } = {}) => {
  const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
  const visible = (el) => {
    const rect = el.getBoundingClientRect();
    return rect.width > 0 && rect.height > 0 && getComputedStyle(el).visibility !== "hidden";
  };
  const describe = (el) => {
    let text = el.tagName.toLowerCase();
    if (el.tagName === "INPUT") text += `[${el.type}]`;
    const label = el.getAttribute("placeholder") || el.getAttribute("aria-label")
      || el.getAttribute("formcontrolname") || el.name || (el.textContent || "").trim().slice(0, 25);
    let host = el.parentElement;
    while (host && !(host.tagName.includes("-") && !/^(HH|MAT)-/.test(host.tagName))) host = host.parentElement;
    return `${text}${label ? ` "${label}"` : ""} in ${host ? host.tagName.toLowerCase() : "?"}`;
  };
  const reason = (el) => {
    if (!visible(el)) return null;
    if (el.tagName === "INPUT" && ["hidden", "checkbox", "radio"].includes(el.type)) return null;
    const style = getComputedStyle(el);
    const why = [];
    if (el.type === "file") why.push("native file picker");
    if (style.fontSize === "13.3333px") why.push("browser default font");
    if (/inset|outset/.test(style.borderTopStyle)) why.push("browser default border");
    if (el.tagName === "BUTTON" && style.backgroundColor === "rgb(239, 239, 239)") why.push("browser default button");
    return why.length ? why.join(", ") : null;
  };
  const results = JSON.parse(sessionStorage.getItem("uiAudit") || "{}");
  for (const route of routes) {
    history.pushState({}, "", `/${route.replace(/^\//, "")}`);
    dispatchEvent(new PopStateEvent("popstate"));
    await sleep(settleMs);
    const found = new Map();
    const scan = () => document.querySelectorAll("main input, main select, main textarea, main button, "
      + "hh-page-layout input, hh-page-layout select, hh-page-layout textarea, hh-page-layout button")
      .forEach((el) => { const why = reason(el); if (why) found.set(describe(el), why); });
    scan();
    for (const tab of document.querySelectorAll("[role=tab]")) {
      tab.click();
      await sleep(tabMs);
      scan();
    }
    if (found.size) results[route] = [...found].map(([what, why]) => `${what} — ${why}`);
    sessionStorage.setItem("uiAudit", JSON.stringify(results));
  }
  return results;
};
