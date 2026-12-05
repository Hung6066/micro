import { preloadHisHopeDictionaries } from "./dictionaries/his-hope-dictionary-loader";

// Foundation dictionaries are lazy chunks. Download every locale and group once
// before any spec runs, so services built in specs resolve texts synchronously.
beforeAll(() => preloadHisHopeDictionaries());
