import { preloadHisHopeDictionaries } from "@his-hope/frontend-foundation/i18n";

// Foundation dictionaries are lazy chunks loaded by the app initializer. Specs do
// not run it, so download every locale and group once before any spec runs; the
// i18n service then resolves texts synchronously, as the specs expect.
beforeAll(() => preloadHisHopeDictionaries());
