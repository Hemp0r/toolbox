/** Das SDK für die Webseite eines Moduls. Laden: import { api } from "./_toolbox/v1/sdk.js" */

/** Warum etwas nicht ging. */
export class ToolboxError extends Error {
  /** Der HTTP-Status; 0: keine Verbindung. */
  readonly status: number;
  /** Die Meldung für Menschen, bei Fehlern der eigenen API deren "detail". */
  readonly detail: string;
  /** Nach so vielen Sekunden lohnt ein neuer Versuch. */
  readonly retryAfter?: number;
}

export interface RequestOptions {
  headers?: { "Content-Type"?: string; Accept?: string };
  signal?: AbortSignal;
}

/** Ein gewöhnliches Objekt geht als JSON hinaus. */
export type Body = string | Blob | ArrayBuffer | ArrayBufferView | FormData | URLSearchParams | object | null;

/**
 * Die eigene API. Pfade gelten ab /api/<id>/ und beginnen ohne Schrägstrich. Ein Status ab 300 wird zum ToolboxError, ebenso eine
 * Weiterleitung. Je Anfrage gehen höchstens 30 MB.
 */
export const api: {
  get(path: string, options?: RequestOptions): Promise<Response>;
  delete(path: string, options?: RequestOptions): Promise<Response>;
  post(path: string, body?: Body, options?: RequestOptions): Promise<Response>;
  put(path: string, body?: Body, options?: RequestOptions): Promise<Response>;
  patch(path: string, body?: Body, options?: RequestOptions): Promise<Response>;
  /** Mit POST, wenn "method" nichts anderes sagt. Meldet, wie viele Bytes schon hinaus sind. */
  upload(
    path: string, file: Body,
    options?: RequestOptions & { method?: "POST" | "PUT"; onProgress?(sent: number, total: number): void }): Promise<Response>;
  /** Der Inhalt der Antwort kommt Stück für Stück. Höchstens 4 zugleich; nach 10 Minuten endet jede. */
  stream(path: string, options?: RequestOptions): Promise<Response>;
};

/** Eine Datei aus dem eigenen Paket, neben der Seite. Direkt laden kann sie ein Skript hier nicht. */
export function file(path: string): Promise<ArrayBuffer>;

/** Ein klassischer Worker aus einer Datei des Pakets. Er darf kein "import" enthalten. */
export function worker(path: string): Promise<Worker>;

/** In welcher Sprache die Toolbox gerade erscheint. */
export const language: "en" | "de";

/** Nur für die Anzeige. Rechte prüft das Backend des Moduls. */
export const user: Promise<{ name: string; roles: string[] }>;

/** Öffnet eine Unterseite, also /m/<id>/<path>, ohne neu zu laden. Danach kommt "navigate". */
export function navigate(path: string, options?: { replace?: boolean }): Promise<void>;

export interface Theme {
  mode: "light" | "dark";
  /** Stehen auch als --toolbox-background usw. in CSS bereit. */
  colors: Record<"background" | "surface" | "text" | "muted" | "accent" | "danger", string>;
}

/** Den letzten Stand gibt es sofort, auch beim Start. Zurück kommt das Abmelden. */
export function on(event: "navigate", handler: (path: string) => void): () => void;
export function on(event: "theme", handler: (theme: Theme) => void): () => void;

/** Fragt den Nutzer und öffnet dann einen neuen Tab. false: Er wollte nicht. */
export function openLink(url: string): Promise<boolean>;

/** Einstellungen in diesem Browser, je Modul und Nutzer, zusammen 64 KB. Nichts Vertrauliches, und nicht für immer. */
export const storage: {
  get(key: string): Promise<unknown>;
  set(key: string, value: unknown): Promise<void>;
  remove(key: string): Promise<void>;
};

/** Ein ungespeicherter Text bis 1 MB. Er übersteht einen Seitenwechsel und eine neue Anmeldung, nicht aber das Neuladen. */
export const draft: { get(): Promise<string>; set(text: string): Promise<void> };

/** Direkt im Klick aufrufen, gern mit einem Versprechen auf den Text. */
export function copy(text: string | Promise<string>): Promise<void>;

/** Speichert eine Datei beim Nutzer. Ein Link mit "download" geht hier in Safari nicht. */
export function save(name: string, data: Body): Promise<void>;

/**
 * Der Browser lädt eine Datei der eigenen API herunter, ohne sie in den Speicher zu holen. "name" gilt nur, wenn die Antwort keinen
 * nennt. Fertig ist das Versprechen, sobald der Browser beginnt; was danach schiefgeht, zeigt nur er. Höchstens zehn beginnen zugleich.
 */
export function download(path: string, name?: string): Promise<void>;

/**
 * Meldet die Seite als beschäftigt: Wechselt der Nutzer in der Toolbox zu einer anderen Seite, arbeitet diese unsichtbar weiter, bis
 * alle Aufrufe beendet sind. Zurück kommt die Funktion, die diesen beendet. Unsichtbar ergeben navigate, openLink, copy und download den
 * Fehler 409, und "focus()" hat keine Wirkung.
 */
export function busy(): () => void;

/** Eine Meldung für Vorleser, höchstens 200 Zeichen. */
export function announce(text: string): void;

/** Knöpfe über der Seite, höchstens 10. Der Knopf ist gesperrt, bis "run" fertig ist. Zurück kommt das Entfernen. */
export const actions: { register(id: string, name: string, run: () => unknown): () => void };
