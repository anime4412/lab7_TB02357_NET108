# DESIGN.md — LibraryHub.Next Design System

> **Theme:** *Athenaeum Cobalt & Obsidian Atelier*  
> **Updated:** 2026-11-28  
> **Source CSS:** [`design-system.css`](src/LibraryHub.Web/wwwroot/css/design-system.css) + [`atelier-theme.css`](src/LibraryHub.Web/wwwroot/css/atelier-theme.css) + [`_Layout.cshtml`](src/LibraryHub.Web/Views/Shared/_Layout.cshtml)

---

## 1. Visual Theme & Atmosphere

**LibraryHub.Next** pairs warm archival editorial print elegance with tactile studio software precision — avoiding generic SaaS template aesthetics:
- **Editorial Contrast:** Classic serif display headings (`Newsreader`) set against crisp Vietnamese sans-serif UI copy (`Be Vietnam Pro`), grounded on a warm archival paper canvas (`#f6f4ef`).
- **Observatory Accentuation:** Deep Midnight Indigo (`#0b1324`) anchors navigation bars, community banners, portal heroes, footers, and the admin sidebar, balanced by Studio Cobalt (`#1d3e8a`) primary actions and Burnished Amber/Gold (`#d97706`) highlights.
- **Dark Mode ("Obsidian & Amber Atelier"):** Switches cleanly via `[data-theme="dark"]` to deep obsidian surfaces (`#090d16`, `#111827`) with warm amber primary actions (`#f59e0b`) and subtle top inner highlights (`inset 0 1px 0 rgba(254, 243, 199, 0.08)`).
- **CSS Cascade Order:**
  1. `bootstrap.min.css` is imported strictly inside `@layer bootstrap` (`_Layout.cshtml`) so utility helpers remain available without overriding component tokens.
  2. `design-system.css` defines structural layout, grids, portal cards, analytics, QR cards, and modal primitives.
  3. `atelier-theme.css` holds the authoritative `:root` / `[data-theme="dark"]` palette, frosted glass header styling, card rims, and responsive layout integrity rules.

---

## 2. Color Palette & Semantic Roles

### Light Mode (`:root`)
| Token | Value | Semantic Role |
|---|---|---|
| `--paper` | `#f6f4ef` | Primary archival warm canvas background |
| `--surface` | `#ffffff` | Cards, panels, modals, inputs, sticky surfaces |
| `--surface-soft` | `#ede9e0` | Recessed chips, table hover, collapsed drawer items, secondary tracks |
| `--ink` | `#0f172a` | Primary headings and body copy |
| `--ink-soft` | `#4e5d73` | Secondary metadata, table column headers, muted subtitles |
| `--line` | `rgba(15, 23, 42, 0.10)` | Hairline borders across cards, tables, dividers |
| `--brand` | `#1d3e8a` | Primary CTAs, active tabs, chart borrow bars, eyebrows, active borders |
| `--brand-hover` | `#16306d` | Primary CTA hover state |
| `--brand-2` | `#b46917` | Warm editorial emphasis, secondary highlights, unread badges |
| `--accent` / `--gold` | `#d97706` | Star ratings, return chart bars, category hover icon, focus accents |
| `--gold-glow` | `rgba(217, 119, 6, 0.24)` | Subtle ambient amber glow |
| `--navy` | `#0b1324` | Topbar, Admin sidebar, Footer, Portal Hero, Community Banner, Tooltips |
| `--danger` | `#dc2626` | Destructive actions (lock account, soft-delete, emergency recall, alerts) |
| Stock Available *(class)* | `#059669` on `rgba(16, 185, 129, 0.11)` | Live availability pill (`.pp-stock-label.is-available`) |
| Stock Out *(class)* | `#dc2626` on `rgba(239, 68, 68, 0.10)` | Out-of-stock pill (`.pp-stock-label.is-out`) |

### Dark Mode (`[data-theme="dark"]`)
| Token | Value | Semantic Role |
|---|---|---|
| `--paper` | `#090d16` | Deep obsidian background |
| `--surface` | `#111827` | Elevated cards and dialogs |
| `--surface-soft` | `#1a2334` | Recessed tracks and secondary containers |
| `--ink` | `#f8fafc` | Primary light copy |
| `--ink-soft` | `#94a3b8` | Muted copy and table headers |
| `--line` | `rgba(245, 158, 11, 0.18)` | Warm amber-tinted structural hairlines |
| `--brand` / `--brand-hover` | `#f59e0b` / `#fbbf24` | Inverted amber primary CTAs (dark label `#090d16`) |
| `--brand-2` | `#38bdf8` | Cool sky secondary accent |
| `--navy` | `#05080f` | Deepest chrome anchor |
| Stock Available / Out | `#34d399` / `#f87171` | High-contrast dark-mode availability labels |

---

## 3. Typography

- **Display / Headings:** `"Newsreader", Georgia, serif`
  - Used for `h1`, `h2`, KPI figures (`.metric strong`), book card titles (`.pp-book-info h3`), and modal headings.
  - Tight editorial tracking: `letter-spacing: -0.025em`.
- **Body / UI:** `"Be Vietnam Pro", system-ui, sans-serif`
  - Base size: `15px–16px`, `line-height: 1.65`.
  - OpenType features enabled: `font-feature-settings: "cv02", "cv03", "cv04", "cv11"`.
- **Micro-Labels & Eyebrows:**
  - `.eyebrow`: `0.72rem`, `font-weight: 700`, `text-transform: uppercase`, `letter-spacing: 0.16em`, `color: var(--brand)`.
  - `.data-table th` & stacked card `td::before`: `0.66rem–0.68rem`, `font-weight: 700`, `text-transform: uppercase`, `letter-spacing: 0.08em`.
- **Monospace:** `ui-monospace, SFMono-Regular, Consolas, monospace` for ISBNs, transaction codes (`FT...`), and QR tokens (`LH:SLIP:...`).

---

## 4. Shape, Elevation & Spacing System

- **Container Shell:** `.shell { width: min(1280px, calc(100% - 40px)); margin-inline: auto; }` (`calc(100% - 24px)` on `<= 560px`).
- **Spacing Scale:**
  - `--space-1: 0.35rem` · `--space-2: 0.7rem` · `--space-3: 1rem` · `--space-4: 1.5rem` · `--space-5: 2.25rem` · `--space-6: 3.5rem` · `--space-7: 5.5rem`
- **Border Radii:**
  - `--radius-sm: 8px` (inputs, mobile rows, inner panels)
  - `--radius: 14px` (cards, tables, notifications, metrics)
  - `--radius-lg: 20px` (dialogs, auth cards, digital pass, hero pillars bar, community banner)
  - `999px` (all `.button` pills, search bars, quick chips, status badges, icon actions)
- **Elevation Shadows:**
  - **Light `--shadow`:** `0 18px 44px -12px rgba(15, 23, 42, 0.10), 0 4px 12px rgba(15, 23, 42, 0.04)`
  - **Dark `--shadow`:** `0 24px 56px -14px rgba(0, 0, 0, 0.65), 0 0 24px -6px rgba(245, 158, 11, 0.14)`

---

## 5. Component Specifications

### Global Header (`.site-header-wrap`)
- Frosted translucent glass: `backdrop-filter: blur(22px) saturate(165%)`, sticky top (`z-index: 20`).
- Mirrors Bootstrap `navbar-expand-xl`:
  - **`>= 1200px`:** Single row (`flex: 1 1 auto; min-width: 0;` center nav with `flex-shrink: 0` items; zero overlap between `.brand`, `#main-navigation`, and `.header-actions`).
  - **`<= 1199.98px`:** Collapses `#main-navigation` into `#menu-toggle` (`☰`) dropdown below the header; `.user-chip` is hidden `<= 1520px`.

### Buttons & Actions
- All `.button` / `.button-small` controls enforce `white-space: nowrap` and `border-radius: 999px`.
- `.button.danger-button` uses crisp tinted red framing (`color-mix(in srgb, var(--danger) 10%, var(--surface))`, border `42%` danger, text `var(--danger)`) transitioning to solid `#dc2626` with white ink on hover.
- Action groups (`.admin-heading .action-row`, `.row-actions`) use `flex-wrap: wrap` so dense button groups never clip horizontally.

### Category Overlay Cards (`.category-card.pp-cat-overlay`)
- `16 / 12` visual card with bottom gradient scrim (`.pp-cat-scrim`).
- Center circular icon (`.pp-cat-icon-circle`: `48x48`, `left: 50%; top: 38%; transform: translate(-50%, -50%)`).
- **Invariant:** On hover, KEEP `transform: translate(-50%, -50%)` completely stationary — only animate `background-color` and `border-color` to amber/gold (`color-mix(in srgb, var(--accent) 88%, transparent)`). Never apply standalone `scale(...)` that drops `translate(-50%, -50%)`.

### Book Cards (`.book-card`) & Ratings
- `2 / 3` cover aspect ratio inside `.cover-shell`, lifting `translateY(-5px)` on hover.
- Displays authentic star ratings (`0.0 ☆☆☆☆☆` / `Chưa đánh giá` when unrated — zero synthetic fallback scores).
- Live availability indicator dot + status pill (`.pp-stock-label`).

### Admin 2-Pane Independent Workspace (`.admin-shell`)
- Desktop (`>= 901px`): `html:has(.admin-shell)` and `body:has(.admin-shell)` lock to `100dvh; overflow: hidden;`, turning `.admin-nav` and `.admin-main` into two **completely independent scroll containers**:
  - **Left Pane (`.admin-nav`):** Pinned `.admin-nav-top` brand, independently scrollable `.admin-nav-scroll`, and pinned `.admin-nav-footer` (`Trang công khai` + `Đăng xuất`). Active link gets a `3px` amber left border + warm highlight.
  - **Right Pane (`.admin-main`):** `overflow-y: auto; overscroll-behavior: contain;`.

### Admin CRUD Modals (`<dialog class="library-dialog admin-modal">`)
- Create/Edit/Lock/Walk-in/Return/QR Scanner forms open exclusively in centered `<dialog>` popups (`.admin-modal` max `640px`, `.admin-modal-wide` max `860px`) with internal scroll (`max-height: 90dvh`) and `rgba(8, 24, 21, 0.58)` blurred backdrop — never rendered inline above tables.

### Admin Data Tables & Mobile Stacked Cards
- All `.data-table` elements keep `width: 100%; min-width: 0; table-layout: auto;` inside `.data-table-wrap`.
- Below `767.98px`, `.book-management-table`, `.readers-table`, `.employees-table`, `.audit-table`, and `.moderation-table` collapse into vertical stacked cards: `thead` is visually hidden and each cell displays `td::before { content: attr(data-label); }`.

### QR, Digital Reader Card, VietQR & Analytics Charts
- **QR Images (`.qr-image`):** Always framed on `#ffffff` background with `6px` padding (quiet zone) for reliable camera scanning even in Dark Mode.
- **Digital Reader Pass (`.digital-reader-card`):** Pine/indigo gradient (`#17291f` -> `#2f4e3d`) bordered in `rgba(196, 154, 82, 0.45)`, displaying reader metadata + `/qr/reader/{id}.svg`.
- **VietQR Payment Card (`.vietqr-box`):** Side-by-side QR SVG + bank details with 1-click `.copy-chip` buttons and `"Tôi đã chuyển khoản"` submission (`PendingApproval` amber callout `.vietqr-pending-banner`).
- **Analytics Charts (`admin-analytics.js`):** Pure inline SVG charts (Trend bar chart with dark `--navy` hover tooltip, Category Donut, Fine Breakdown horizontal progress bars, Stacked Inventory Health bar) using theme variables.

### Public AI Chatbot (`#lh-chatbot-root`)
- Rendered **only** on public and reader routes (never in `/admin/*`).
- Features pill FAB trigger (`Trợ lý AI`), message bubbles, book recommendation cards, and the highlighted gold action chip `.lh-chat-support-chip` (`Yêu cầu hỗ trợ`) for direct staff ticket escalation.

---

## 6. Responsive Breakpoints

| Breakpoint | Width | Key Layout Adaptations |
|---|---|---|
| `xl` Desktop | `>= 1200px` | Full single-row header nav, `240px` admin sidebar, 4-col home/category grids |
| `lg` Compact Laptop | `901px – 1199.98px` | Header collapses `nav` into `#menu-toggle` drawer; admin sidebar narrows to `205px`; tighter table cell padding |
| `md` Tablet | `<= 900px` | Single-column `.admin-shell` with sticky horizontal `.admin-nav`, 2-col book/category grids |
| `sm` Large Mobile | `<= 767.98px` | Admin tables collapse to `data-label` stacked cards; filter bars stretch full width |
| `xs` Mobile | `<= 575.98px` | Compact header (hides brand subtitle, cart text label & register CTA), stacked notifications, `main { overflow-x: clip; }` |

---

## 7. Motion, Accessibility & Design Guardrails

- **Motion Tokens:** `--ease-out: cubic-bezier(0.23, 1, 0.32, 1)`, `--dur-fast: 160ms`, `--dur-ui: 220ms`. Full opt-out under `@media (prefers-reduced-motion: reduce)`.
- **Verified Do / Don't Rules:**
  - **DO** disable `Lenis` whenever `.admin-shell` is present so the 2 scroll panes scroll crisply and independently.
  - **DO** wrap Bootstrap import in `@layer bootstrap` and check `1280px`, `1024px`, and `390px` after layout changes.
  - **DON'T** apply `.reveal-ready` (`opacity: 0`) inside `.admin-shell` or `.portal-layout` (panels must be immediately visible).
  - **DON'T** drop `translate(-50%, -50%)` when styling `:hover` on `.pp-cat-icon-circle`.
  - **DON'T** show `#lh-chatbot-root` inside `/admin/*` pages or expose raw JSON diffs in Audit Logs (`AuditLogFormatter` translates fields into Vietnamese).
