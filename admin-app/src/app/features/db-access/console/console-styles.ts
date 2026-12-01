/**
 * Shared look of the console's own controls (inputs, selects, small text buttons, banners), so native browser
 * controls match the design tokens. Added to each console component's `styles`.
 */
export const CONSOLE_CONTROL_STYLES = `
  input:not([type="checkbox"]):not([type="radio"]),
  select {
    box-sizing: border-box;
    height: 2rem;
    padding: 0 var(--space-sm, 0.5rem);
    border: thin solid var(--color-border, #d0d4da);
    border-radius: var(--radius-sm, 0.25rem);
    background: var(--color-surface, #fff);
    color: var(--color-text, inherit);
    font: inherit;
    font-size: 0.85rem;
    min-width: 0;
  }
  input:not([type="checkbox"]):not([type="radio"]):focus-visible,
  select:focus-visible {
    outline: medium solid var(--color-focus, var(--color-primary, #1d4ed8));
    outline-offset: 0;
    border-color: var(--color-primary, #1d4ed8);
  }
  input::placeholder {
    color: var(--color-text-muted, #6b7280);
  }
  .link {
    display: inline-flex;
    align-items: center;
    gap: var(--space-xs, 0.25rem);
    height: 1.75rem;
    padding: 0 var(--space-sm, 0.5rem);
    border: thin solid transparent;
    border-radius: var(--radius-sm, 0.25rem);
    background: none;
    color: var(--color-primary, #1d4ed8);
    font: inherit;
    font-size: 0.8rem;
    cursor: pointer;
    white-space: nowrap;
  }
  .link:hover:not(:disabled) {
    background: var(--color-primary-soft, #eff6ff);
    border-color: var(--color-primary-soft, #dbeafe);
  }
  .link:focus-visible {
    outline: medium solid var(--color-focus, var(--color-primary, #1d4ed8));
  }
  .link:disabled {
    color: var(--color-text-muted, #9ca3af);
    cursor: default;
  }
  .banner {
    display: flex;
    gap: var(--space-sm, 0.5rem);
    align-items: center;
    margin: var(--space-xs, 0.25rem) 0;
    padding: var(--space-sm, 0.5rem) var(--space-md, 0.75rem);
    border-radius: var(--radius-sm, 0.25rem);
    border-left: thick solid currentColor;
    font-size: 0.85rem;
  }
  .banner.warning {
    color: var(--color-warning-text, #92400e);
    background: var(--color-warning-soft, #fef3c7);
  }
  .banner.danger {
    color: var(--color-danger-text, #991b1b);
    background: var(--color-danger-soft, #fee2e2);
  }
  .banner.info {
    color: var(--color-info-text, #1e3a8a);
    background: var(--color-info-soft, #eff6ff);
  }
`;
