import i18n from 'i18next';
import { initReactI18next } from 'react-i18next';
import en from './locales/en.json';
import lt from './locales/lt.json';

const KEY = 'ebank.lang';
const saved = typeof window !== 'undefined' ? window.localStorage.getItem(KEY) : null;
i18n.use(initReactI18next).init({
  resources: { EN: { translation: en }, LT: { translation: lt } },
  lng: saved === 'LT' || saved === 'EN' ? saved : 'EN',
  fallbackLng: 'EN',
  interpolation: { escapeValue: false },
});
export function setAppLanguage(lang: 'EN' | 'LT') {
  window.localStorage.setItem(KEY, lang);
  void i18n.changeLanguage(lang);
}
export default i18n;
