/**
 * Compatibility barrel for `@his-hope/frontend-foundation/ui`.
 *
 * The UI kit is published as finer secondary entry points so bundlers can
 * place each one in the chunk that uses it (an app shell no longer pulls the
 * data table into the initial bundle). Import from the specific entry point
 * in new code; this barrel re-exports all of them so existing imports keep
 * compiling. With `"sideEffects": false`, re-exports the importer does not
 * use are dropped and the rest stay in their own modules.
 */
export * from "@his-hope/frontend-foundation/ui/shell";
export * from "@his-hope/frontend-foundation/ui/forms";
export * from "@his-hope/frontend-foundation/ui/select";
export * from "@his-hope/frontend-foundation/ui/dialogs";
export * from "@his-hope/frontend-foundation/ui/data-table";
export * from "@his-hope/frontend-foundation/ui/mobile";
