import '@testing-library/jest-dom/vitest'
import '@/i18n'
// jsdom has no native IndexedDB implementation. App.tsx now calls registerOfflineSync() (and
// therefore indexedDB.open) on mount whenever a Household session is ready, so every test that
// renders App needs this available globally, not just the offline-queue-specific test files.
import 'fake-indexeddb/auto'

// jsdom 31.1 added a real matchMedia that evaluates against its default 1024px viewport, which
// would switch every test to the wide layout. Remove it so the default stays narrow; tests that
// need a match stub it themselves. Deleted rather than stubbed with vi.stubGlobal, because
// vi.unstubAllGlobals() in a test would bring jsdom's version back.
Reflect.deleteProperty(globalThis, 'matchMedia')
