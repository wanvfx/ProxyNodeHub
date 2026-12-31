// Static responsive checks for the Web UI. Runs in plain Node (no browser needed):
//   node tests/web-responsive-check.js
const fs = require("node:fs");
const path = require("node:path");

const root = path.resolve(__dirname, "..");
const css = fs.readFileSync(path.join(root, "web", "wwwroot", "app.css"), "utf8");
const html = fs.readFileSync(path.join(root, "web", "wwwroot", "index.html"), "utf8");

const assert = (value, message) => { if (!value) throw new Error(message); };

// 1) Braces stay balanced so a broken media block cannot silently swallow later rules.
const open = (css.match(/\{/g) || []).length;
const close = (css.match(/\}/g) || []).length;
assert(open === close && open > 0, `app.css braces must balance (open=${open}, close=${close})`);

// 2) Mobile viewport is declared and covers notched devices.
assert(/<meta\s+name="viewport"[^>]*width=device-width/.test(html), "viewport meta must declare device-width");
assert(/viewport-fit=cover/.test(html), "viewport meta must opt into safe areas");

// 3) Breakpoints exist for small phones and narrow phones.
assert(/@media\s*\(max-width:\s*699px\)/.test(css), "app.css must define the 699px breakpoint");
assert(/@media\s*\(max-width:\s*420px\)/.test(css), "app.css must define the 420px breakpoint");
assert(/@media\s*\(min-width:\s*700px\)/.test(css), "app.css must define the 700px breakpoint");
assert(/@media\s*\(min-width:\s*1000px\)/.test(css), "app.css must define the 1000px breakpoint");

// 4) Inputs stay at 16px on small screens so iOS does not zoom the page on focus.
const narrowStart = css.indexOf("@media (max-width: 699px)");
const narrowEnd = css.indexOf("@media (max-width: 420px)");
const narrowBlock = css.slice(narrowStart, narrowEnd > narrowStart ? narrowEnd : undefined);
assert(/input,\s*select,\s*textarea,\s*\.copy-row input\s*\{\s*font-size:\s*1rem;/.test(narrowBlock),
  "small screens must keep form controls at 16px");
assert(/env\(safe-area-inset-left\)/.test(narrowBlock) && /env\(safe-area-inset-right\)/.test(narrowBlock),
  "small screens must pad for horizontal safe areas");

// 5) Wide tables scroll inside their own container instead of the page.
for (const selector of [".table-scroll", ".repo-scroll", ".node-table-scroll"]) {
  assert(css.includes(selector), `app.css must style ${selector}`);
}
assert(/-webkit-overflow-scrolling:\s*touch/.test(css) && /overscroll-behavior-x:\s*contain/.test(css),
  "scroll containers must enable touch momentum and contain horizontal chaining");
assert(/\.table-scroll\s*\{[^}]*overflow-x:\s*auto/.test(css), "table-scroll must scroll horizontally");

// 6) Repository rows become cards below 1000px and stay real table rows above it.
assert(/\.repo-table tr\s*\{[^}]*display:\s*grid/.test(css), "repo rows must be grid cards on narrow screens");
const wideStart = css.indexOf("@media (min-width: 1000px)");
const wideBlock = css.slice(wideStart);
assert(/\.repo-table tr\s*\{[^}]*display:\s*table-row/.test(wideBlock), "repo rows must be table rows on wide screens");
assert(/\.repo-table thead\s*\{[^}]*clip-path:\s*inset\(50%\)/.test(css), "narrow screens hide the table header visually");

// 7) Touch targets stay at least 44px.
assert(/\.button,\s*\.icon-button\s*\{[^}]*min-height:\s*44px/.test(css), "buttons must meet the 44px touch target");
assert(/\.repo-name-button\s*\{[^}]*min-height:\s*44px/.test(css), "repo name buttons must meet the 44px touch target");
assert(/\.choice-trigger\s*\{[^}]*min-height:\s*44px/.test(css), "custom selects must meet the 44px touch target");
assert(/\.choice-options\s*\[role="option"\]\s*\{[^}]*min-height:\s*44px/.test(css), "select options must meet the 44px touch target");

// 8) Reduced motion is respected.
assert(/@media\s*\(prefers-reduced-motion:\s*reduce\)/.test(css), "app.css must honour reduced-motion");

console.log("Web UI responsive checks passed: breakpoints, safe areas, 16px controls, scroll containers, cards, touch targets.");
