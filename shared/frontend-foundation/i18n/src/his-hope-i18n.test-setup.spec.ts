import { preloadHisHopeDictionaries } from "./dictionaries/his-hope-dictionary-loader";

// Foundation dictionaries are lazy chunks. Download every locale and group once
// before any spec runs, so services built in specs resolve texts synchronously.
beforeAll(() => preloadHisHopeDictionaries());

// HisHopeI18nService persists the locale in localStorage and on <html lang>,
// and a new service restores it from there. Put both back after every spec so
// a spec that switches locale cannot change the language of a later spec in
// the random run order.
const initialDocumentLang = document.documentElement.lang;
const initialStoredLocale = localStorage.getItem("hh-locale");
afterEach(() => {
  document.documentElement.lang = initialDocumentLang;
  if (initialStoredLocale === null) localStorage.removeItem("hh-locale");
  else localStorage.setItem("hh-locale", initialStoredLocale);
});
