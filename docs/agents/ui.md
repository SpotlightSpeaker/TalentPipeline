# UI conventions

The spec asks for IBM colors, Carbon-inspired layouts, and WCAG 2.2 AA. The web app uses **Tailwind CSS v4** with an IBM theme: IBM Plex, IBM Blue, soft surfaces with rounded corners, and a dark theme. Everything is defined in `webApp/src/styles.css`; there is no `tailwind.config.js` (v4 reads `@theme` from the CSS, and `webApp/.postcssrc.json` plugs it into the Angular build).

## Styling: utilities first, shared classes for repeated parts

- Style templates with Tailwind utilities that use the theme's colors. They switch for dark mode by themselves, so do not write `dark:` variants.
- Use the shared component classes (table below) for buttons, fields, notices, tags, tables and tiles, so every page behaves the same. Add utilities next to them for layout (`class="tile grid gap-4"`).
- Page `.css` files are for what utilities cannot express. Most pages need none; delete one when it empties.
- Never hard-code hex colors or Tailwind palette colors (`bg-blue-600`, `text-gray-500`) in templates. Use the theme colors below.

### Theme colors

| Utility suffix | Use |
| --- | --- |
| `canvas` | Page background |
| `surface`, `surface-2`, `surface-hover` | Cards and panels; subtle fills; hover |
| `line`, `line-strong` | Borders; control borders |
| `ink`, `ink-2`, `ink-3` | Text: primary, secondary, tertiary |
| `brand`, `brand-ink`, `brand-soft`, `brand-soft-2` | IBM Blue accents: borders and icons; blue text; tinted fills |
| `brand-solid`, `brand-solid-hover` | Filled blue surfaces with white text (`text-on-brand`) |
| `bob`, `bob-ink`, `bob-soft` | Anything Bob (IBM's AI) produced: recommendations, Match Factor, summaries |
| `success`, `danger`, `warning` (+ `-ink`, `-soft`) | Status |

For example: `bg-surface border border-line rounded-xl`, `text-ink-2`, `bg-brand-soft text-brand-ink`.

Shape: controls `rounded-lg`, cards `rounded-xl`, feature panels `rounded-2xl`, tags and avatars `rounded-full`. Use `shadow-raised` only on hover for clickable cards; resting surfaces use a border.

Icons: `<talent-icon name="calendar" />` from `webApp/src/app/shell/icon.ts`. Add a path there rather than adding an icon package.

## Shell

- `webApp/src/app/shell/app-shell.*` renders the header (product name, signed-in user, Sign out) and, for signed-in participants, the side navigation `<nav aria-label="Pilot tools">`.
- Navigation items per role, with their icons, live in `webApp/src/app/shell/navigation.ts`. The role dashboard shows the first item as its "Start here" card and the rest as tiles. Add a new page there, not as a link list on another page.
- Pages do not need "Back to dashboard" links; the side navigation covers that. Keep in-page links that go somewhere specific (for example "All surveys" back to a list).
- Browser tests open a tool through the side navigation: `page.getByRole('navigation', { name: 'Pilot tools' }).getByRole('link', { name: 'Events' })`.

## Page structure

```html
<section class="page">
  <header class="page-header">
    <h1>Page title</h1>
    <p class="page-description">One sentence on what this page is for.</p>
  </header>
  <section class="page-section" aria-labelledby="x-heading">
    <div class="section-header"><h2 id="x-heading">Section</h2> <!-- optional actions --></div>
    <div class="tile">…</div>
  </section>
</section>
```

- One `h1` per page. Section headings are `h2`, items inside tiles `h3`.
- Wrap the page title and its actions in `.page-header-row` when the page has a primary action (place it in `.page-actions`).
- Group related content in a `.tile`. Use `.tile-grid` for a grid of tiles, `.tile-list` on a `ul` of tiles, `.two-column` for a main column with a side column.

## Shared component classes

| Need | Use |
| --- | --- |
| Main action | `button.primary` (one per form or view) |
| Other actions | `.secondary` (outlined neutral), `.tertiary` (outlined blue), `.ghost` (text), `.danger` |
| Compact buttons in rows and tables | add `.small` |
| Button groups | `.button-row` |
| Form field | `.field` > `label` + control + optional `p.field-note`; side-by-side fields in `.field-row` |
| Checkbox or radio with label | `label.choice` inside `.choice-group` (`.inline` for horizontal) |
| Success, error, warning, info messages | `.notice`, `.notice.error`, `.notice.warning`, `.notice.info` with `role="status"` or `role="alert"` |
| Status labels | `span.tag` with `.blue`, `.green`, `.red`, `.purple`, `.teal`, `.yellow` (gray by default) |
| Tables | `.table-wrap` > `table.data-table`; right-align numbers with `.numeric` |
| Key/value facts | `dl.details` |
| Figures | `.stat-grid` > `.stat` > `.stat-label` + `.stat-value` |
| Nothing to show yet | `.empty-state` with a sentence that says what to do next |
| Secondary text | `.meta` |

## Rules

- Sentence case everywhere. No all-caps labels. Buttons say what happens ("Save profile", not "Submit").
- Keep accessible names stable: tests find controls by role and name. Changing a visible label means updating the browser tests that use it.
- Every interactive element keeps the global `:focus-visible` outline. Do not remove outlines.
- Text on `brand-solid` is white; text on `-soft` fills uses the matching `-ink` color. Both pass WCAG AA in light and dark.
- Layouts must work at 320 px wide without horizontal page scrolling; wide tables scroll inside `.table-wrap`.
