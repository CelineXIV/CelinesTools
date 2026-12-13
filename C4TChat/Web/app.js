"use strict";

const WATCHDOG_TIMEOUT_MS = 40_000;
const COMPOSE_MAX_HEIGHT_PX = 168;
const MAX_RENDERED_MESSAGES = 500;
const HISTORY_PAGE_SIZE = 80;
const GROUP_WINDOW_MS = 5 * 60 * 1000;
const BOTTOM_TOLERANCE_PX = 48;

const THEME_KEY = "c4tchat-theme";
const FONT_KEY = "c4tchat-font";
const NOTIFY_SOUND_KEY = "celineschat-notify-sound";
const NOTIFY_VIBRATE_KEY = "celineschat-notify-vibrate";

const THEMES = [
  { id: "game", bg: "#0f1115", accent: "#8b92a3" },
  { id: "dark", bg: "#0f1115", accent: "#4a9eff" },
  { id: "light", bg: "#f3f4f7", accent: "#2f6fed" },
  { id: "c4t", bg: "#04060e", accent: "#2878ff" },
  { id: "c4t-lila", bg: "#08040e", accent: "#b026ff" },
  { id: "classic", bg: "#120d09", accent: "#ff8a2b" },
];

const FONT_SIZES = { s: "14px", m: "15px", l: "17px" };

const STRINGS = {
  en: {
    loginHint: "Enter the code or password shown in the plugin's settings.",
    connect: "Connect",
    loginFailed: "Login failed.",
    noServer: "Could not reach the server.",
    offline: "Connection lost - reconnecting...",
    search: "Search messages...",
    menu: "Menu",
    bookmarks: "Bookmarks",
    appearance: "Appearance",
    theme: "Design",
    textSize: "Text size",
    notifications: "Notifications (whispers & mentions)",
    sound: "Play a sound",
    vibrate: "Vibrate",
    logout: "Log out",
    themes: { game: "Like in game", dark: "Dark", light: "Light", c4t: "C4T Blue", "c4t-lila": "C4T Purple", classic: "Classic" },
    sizes: { s: "Small", m: "Medium", l: "Large" },
    channel: "Channel",
    whisper: "Whisper",
    open: "Open",
    party: "Party",
    channels: "Channels",
    linkshells: "Linkshells",
    cwls: "Cross-world Linkshells",
    whispers: "Whispers",
    tabs: "Tabs",
    reply: "Reply",
    replyWhisper: "Reply (whisper)",
    whisperTo: (name) => `Whisper ${name}`,
    bookmark: "Bookmark",
    removeBookmark: "Remove bookmark",
    copy: "Copy text",
    yourNote: "Your note",
    noBookmarks: "No bookmarks yet - tap a message to bookmark it.",
    closeWhisper: "Close whisper",
    newMessages: "New messages",
    jumpNew: (n) => `${n} new`,
    jumpBottom: "Jump to bottom",
    repeated: (n) => `Repeated ${n} times`,
    error: "Something went wrong.",
    noConnection: "No connection.",
    favorite: "Favourite",
    friend: "Friend",
    fc: "FC member",
  },
  de: {
    loginHint: "Gib den Code oder das Passwort aus den Plugin-Einstellungen ein.",
    connect: "Verbinden",
    loginFailed: "Anmeldung fehlgeschlagen.",
    noServer: "Server nicht erreichbar.",
    offline: "Verbindung getrennt - verbinde neu...",
    search: "Nachrichten durchsuchen...",
    menu: "Menü",
    bookmarks: "Lesezeichen",
    appearance: "Darstellung",
    theme: "Design",
    textSize: "Textgröße",
    notifications: "Benachrichtigungen (Flüstern & Erwähnungen)",
    sound: "Ton abspielen",
    vibrate: "Vibrieren",
    logout: "Abmelden",
    themes: { game: "Wie im Spiel", dark: "Dunkel", light: "Hell", c4t: "C4T Blau", "c4t-lila": "C4T Lila", classic: "Klassisch" },
    sizes: { s: "Klein", m: "Mittel", l: "Groß" },
    channel: "Kanal",
    whisper: "Flüstern",
    open: "Öffnen",
    party: "Gruppe",
    channels: "Kanäle",
    linkshells: "Linkshells",
    cwls: "CW-Linkshells",
    whispers: "Flüstern",
    tabs: "Reiter",
    reply: "Antworten",
    replyWhisper: "Antworten (flüstern)",
    whisperTo: (name) => `${name} anflüstern`,
    bookmark: "Lesezeichen setzen",
    removeBookmark: "Lesezeichen entfernen",
    copy: "Text kopieren",
    yourNote: "Deine Notiz",
    noBookmarks: "Noch keine Lesezeichen - tippe auf eine Nachricht, um eins zu setzen.",
    closeWhisper: "Flüsterchat schließen",
    newMessages: "Neue Nachrichten",
    jumpNew: (n) => `${n} neue`,
    jumpBottom: "Nach unten",
    repeated: (n) => `${n}-mal wiederholt`,
    error: "Etwas ist schiefgelaufen.",
    noConnection: "Keine Verbindung.",
    favorite: "Favorit",
    friend: "Freund",
    fc: "FC-Mitglied",
  },
};

const ICONS = {
  search: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/></svg>',
  menu: '<svg viewBox="0 0 24 24" fill="currentColor"><circle cx="5" cy="12" r="2"/><circle cx="12" cy="12" r="2"/><circle cx="19" cy="12" r="2"/></svg>',
  send: '<svg viewBox="0 0 24 24" fill="currentColor"><path d="M3.4 20.4 21 12 3.4 3.6 3.4 10l12.6 2-12.6 2z"/></svg>',
  close: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M6 6l12 12M18 6 6 18"/></svg>',
  bookmark: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"><path d="M6 3h12v18l-6-4-6 4z"/></svg>',
  logout: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M15 4h4v16h-4M10 8l-4 4 4 4M6 12h10"/></svg>',
  reply: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M10 7 5 12l5 5M5 12h9a5 5 0 0 1 5 5v1"/></svg>',
  whisper: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"><path d="M4 5h16v11H9l-5 4z"/></svg>',
  copy: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round"><rect x="8" y="8" width="12" height="12" rx="2"/><path d="M16 8V4H4v12h4"/></svg>',
};

const RELATION_ICONS = { favorite: "♥", friend: "\u{1F465}", fc: "\u{1F6E1}️" };

const el = (id) => document.getElementById(id);

const state = {
  source: null,
  lastEventAt: 0,
  watchdogTimer: null,
  view: null,
  channelOptions: null,
  sendErrorTimer: null,
  titleUnread: 0,
  searchTerm: "",
  raw: [],
  items: [],
  dividerSeq: null,
  hasMore: false,
  loadingOlder: false,
  unreadTabs: new Map(),
  unreadWhispers: new Map(),
  dividerArmed: false,
  newBelow: 0,
  sheet: null,
};

const BASE_TITLE = document.title;
let audioContext = null;

function lang() {
  const fromView = state.view?.lang;
  if (fromView) {
    return fromView === "de" ? "de" : "en";
  }

  return (navigator.language || "en").toLowerCase().startsWith("de") ? "de" : "en";
}

function t(key, ...args) {
  const value = STRINGS[lang()][key] ?? STRINGS.en[key];
  return typeof value === "function" ? value(...args) : value;
}

function readStored(key, fallback) {
  try {
    return localStorage.getItem(key) ?? fallback;
  } catch {
    return fallback;
  }
}

function writeStored(key, value) {
  try {
    localStorage.setItem(key, value);
  } catch {
  }
}

function readFlag(key, fallback) {
  const value = readStored(key, null);
  return value === null ? fallback : value === "1";
}

function resolvedTheme() {
  const chosen = readStored(THEME_KEY, "game");
  if (chosen !== "game") {
    return THEMES.some((theme) => theme.id === chosen) ? chosen : "dark";
  }

  const design = state.view?.design;
  return design === "c4t" ? "c4t" : design === "c4t-lila" ? "c4t-lila" : "dark";
}

function applyAppearance() {
  const theme = resolvedTheme();
  document.documentElement.setAttribute("data-theme", theme);
  document.documentElement.style.setProperty("--font-size", FONT_SIZES[readStored(FONT_KEY, "m")] ?? FONT_SIZES.m);
  const logo = theme === "c4t" ? "/c4t-logo-blau.png" : "/c4t-logo-lila.png";
  for (const img of document.querySelectorAll(".login-logo, .nav-brand img")) {
    if (img.getAttribute("src") !== logo) {
      img.src = logo;
    }
  }

  const meta = document.querySelector('meta[name="theme-color"]');
  meta?.setAttribute("content", getComputedStyle(document.documentElement).getPropertyValue("--surface").trim() || "#0b0d12");
}

function applyStaticTexts() {
  document.documentElement.lang = lang();
  el("login-hint").textContent = t("loginHint");
  el("login-submit").textContent = t("connect");
  el("search-input").placeholder = t("search");
  el("offline-bar").textContent = t("offline");
  el("search-button").innerHTML = ICONS.search;
  el("menu-button").innerHTML = ICONS.menu;
  el("send-button").innerHTML = ICONS.send;
  el("sheet-close").innerHTML = ICONS.close;
  el("nav-whispers-title").textContent = t("whispers");
}

function pageInBackground() {
  return document.hidden || !document.hasFocus();
}

function updateTitle() {
  document.title = state.titleUnread > 0 ? `(${state.titleUnread}) ${BASE_TITLE}` : BASE_TITLE;
}

function onPageVisibility() {
  if (pageInBackground()) {
    if (state.view?.newMessagesDivider && state.dividerSeq === null) {
      state.dividerArmed = true;
    }

    return;
  }

  state.dividerArmed = false;
  if (state.titleUnread > 0) {
    state.titleUnread = 0;
    updateTitle();
  }
}

function unlockAudio() {
  if (audioContext) {
    if (audioContext.state === "suspended") {
      audioContext.resume().catch(() => {});
    }

    return;
  }

  const Ctx = window.AudioContext || window.webkitAudioContext;
  if (Ctx) {
    audioContext = new Ctx();
  }
}

function playNotifySound(kind) {
  if (!audioContext || audioContext.state !== "running") {
    return;
  }

  const tones = kind === "whisper" ? [880, 1175] : [660, 880];
  const start = audioContext.currentTime;
  tones.forEach((frequency, index) => {
    const osc = audioContext.createOscillator();
    const gain = audioContext.createGain();
    osc.type = "sine";
    osc.frequency.value = frequency;
    const at = start + index * 0.13;
    gain.gain.setValueAtTime(0.0001, at);
    gain.gain.exponentialRampToValueAtTime(0.2, at + 0.02);
    gain.gain.exponentialRampToValueAtTime(0.0001, at + 0.12);
    osc.connect(gain).connect(audioContext.destination);
    osc.start(at);
    osc.stop(at + 0.13);
  });
}

function onNotify(info) {
  if (readFlag(NOTIFY_SOUND_KEY, true)) {
    playNotifySound(info.kind);
  }

  if (readFlag(NOTIFY_VIBRATE_KEY, true) && navigator.vibrate) {
    navigator.vibrate(info.kind === "whisper" ? [120, 80, 120] : [150]);
  }
}

async function main() {
  applyAppearance();
  applyStaticTexts();
  setupViewportHandling();

  el("login-form").addEventListener("submit", onLoginSubmit);
  el("compose-form").addEventListener("submit", (ev) => {
    ev.preventDefault();
    trySend();
  });
  el("compose-text").addEventListener("keydown", (ev) => {
    if (ev.key === "Enter" && !ev.shiftKey && !ev.isComposing) {
      ev.preventDefault();
      trySend();
    }
  });
  el("compose-text").addEventListener("input", onComposeInput);
  el("channel-button").addEventListener("click", openChannelSheet);
  el("menu-button").addEventListener("click", openMenuSheet);
  el("search-button").addEventListener("click", toggleSearch);
  el("search-input").addEventListener("input", () => {
    state.searchTerm = el("search-input").value.trim().toLowerCase();
    applySearch();
  });
  el("jump-button").addEventListener("click", () => scrollToBottom(true));
  el("sheet-close").addEventListener("click", closeSheet);
  el("sheet").addEventListener("click", (ev) => {
    if (ev.target === el("sheet")) {
      closeSheet();
    }
  });
  document.addEventListener("keydown", (ev) => {
    if (ev.key === "Escape" && !el("sheet").hidden) {
      closeSheet();
    }
  });

  const list = el("message-list");
  list.addEventListener("scroll", onListScroll, { passive: true });

  document.addEventListener("pointerdown", unlockAudio);
  document.addEventListener("keydown", unlockAudio);
  document.addEventListener("visibilitychange", onPageVisibility);
  window.addEventListener("focus", onPageVisibility);
  window.addEventListener("blur", onPageVisibility);

  const session = await fetch("/api/session").then((r) => r.ok).catch(() => false);
  if (session) {
    showChat();
  } else {
    showLogin();
  }
}

function showLogin() {
  el("login-screen").hidden = false;
  el("chat-screen").hidden = true;
}

function showChat() {
  el("login-screen").hidden = true;
  el("chat-screen").hidden = false;
  onComposeInput();
  renderNav();
  renderCompose();
  connectEvents();
  fetchChannelOptions();
}

async function onLoginSubmit(ev) {
  ev.preventDefault();
  const button = el("login-submit");
  if (button.disabled) {
    return;
  }

  const errorEl = el("login-error");
  errorEl.hidden = true;
  button.disabled = true;

  try {
    const res = await fetch("/api/auth", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ code: el("login-code").value.trim() }),
      signal: AbortSignal.timeout(8_000),
    });

    if (!res.ok) {
      const body = await res.json().catch(() => ({}));
      errorEl.textContent = body.error || t("loginFailed");
      errorEl.hidden = false;
      return;
    }

    el("login-code").value = "";
    showChat();
  } catch {
    errorEl.textContent = t("noServer");
    errorEl.hidden = false;
  } finally {
    button.disabled = false;
  }
}

async function logout() {
  closeSheet();
  await post("/api/logout", {});
  state.source?.close();
  state.source = null;
  if (state.watchdogTimer) {
    clearInterval(state.watchdogTimer);
    state.watchdogTimer = null;
  }

  showLogin();
}

function setupViewportHandling() {
  if (!window.visualViewport) {
    return;
  }

  const apply = () => {
    const wasAtBottom = isAtBottom();
    document.documentElement.style.setProperty("--app-height", `${window.visualViewport.height}px`);
    if (wasAtBottom) {
      scrollToBottom(false);
    }
  };

  window.visualViewport.addEventListener("resize", apply);
  apply();
}

function connectEvents() {
  state.source?.close();

  const source = new EventSource("/api/events");
  state.source = source;

  source.addEventListener("open", markAlive);
  source.addEventListener("heartbeat", markAlive);
  source.addEventListener("error", () => setConnected(false));

  source.addEventListener("message", (ev) => {
    markAlive();
    appendLive(JSON.parse(ev.data));
    if (pageInBackground()) {
      state.titleUnread++;
      updateTitle();
    }
  });

  source.addEventListener("history", (ev) => {
    markAlive();
    const messages = JSON.parse(ev.data);
    state.raw = messages;
    state.dividerSeq = null;
    state.newBelow = 0;
    state.hasMore = messages.length >= HISTORY_PAGE_SIZE;
    deriveItems();
    rebuildList();
    scrollToBottom(false);
  });

  source.addEventListener("view", (ev) => {
    markAlive();
    const previous = state.view;
    state.view = JSON.parse(ev.data);
    clearActiveUnread();
    applyAppearance();
    applyStaticTexts();
    renderNav();
    renderCompose();
    if (state.sheet === "channel") {
      renderChannelSheet();
    }

    const layoutKeys = ["messenger", "showTimestamps", "dateSeparators", "groupMessages", "collapseRepeats", "lang"];
    if (!previous || layoutKeys.some((key) => previous[key] !== state.view[key])) {
      const atBottom = isAtBottom();
      deriveItems();
      rebuildList();
      if (atBottom) {
        scrollToBottom(false);
      }
    }
  });

  source.addEventListener("activity", (ev) => {
    markAlive();
    onActivity(JSON.parse(ev.data));
  });

  source.addEventListener("notify", (ev) => {
    markAlive();
    onNotify(JSON.parse(ev.data));
  });

  startWatchdog();
}

function markAlive() {
  state.lastEventAt = Date.now();
  setConnected(true);
}

function startWatchdog() {
  if (state.watchdogTimer) {
    clearInterval(state.watchdogTimer);
  }

  state.lastEventAt = Date.now();
  state.watchdogTimer = setInterval(() => {
    if (Date.now() - state.lastEventAt > WATCHDOG_TIMEOUT_MS) {
      setConnected(false);
      connectEvents();
    }
  }, 5_000);
}

function setConnected(connected) {
  el("offline-bar").hidden = connected;
}

function bump(map, key, important) {
  const entry = map.get(key) ?? { count: 0, important: false };
  entry.count++;
  entry.important ||= important;
  map.set(key, entry);
}

function onActivity(info) {
  const view = state.view;
  for (const tabId of info.tabs ?? []) {
    if (!(view && !view.activeWhisperTarget && view.activeTabId === tabId)) {
      bump(state.unreadTabs, tabId, info.important);
    }
  }

  if (info.whisper && view?.activeWhisperTarget !== info.whisper) {
    bump(state.unreadWhispers, info.whisper, true);
  }

  renderNav();
}

function clearActiveUnread() {
  const view = state.view;
  if (!view) {
    return;
  }

  if (view.activeWhisperTarget) {
    state.unreadWhispers.delete(view.activeWhisperTarget);
  } else if (view.activeTabId) {
    state.unreadTabs.delete(view.activeTabId);
  }
}

function buildBadge(entry) {
  const badge = document.createElement("span");
  badge.className = "badge" + (entry.important ? " important" : "");
  const count = entry.count > 99 ? "99+" : String(entry.count);
  badge.textContent = entry.important ? "@" + count : count;
  return badge;
}

function buildTabButton(label, active, unread) {
  const btn = document.createElement("button");
  btn.type = "button";
  btn.className = "tab" + (active ? " active" : "");
  const text = document.createElement("span");
  text.className = "label";
  text.textContent = label;
  btn.appendChild(text);
  if (unread && unread.count > 0 && !active) {
    btn.appendChild(buildBadge(unread));
  }

  return btn;
}

function renderNav() {
  const tabs = el("nav-tabs");
  const whispers = el("nav-whispers");
  tabs.textContent = "";
  whispers.textContent = "";
  const view = state.view;
  if (!view) {
    return;
  }

  let activeButton = null;
  for (const tab of view.tabs) {
    const active = !view.activeWhisperTarget && tab.id === view.activeTabId;
    const btn = buildTabButton(tab.name, active, state.unreadTabs.get(tab.id));
    btn.addEventListener("click", () => {
      if (!active) {
        post("/api/view/tab", { tabId: tab.id });
      }
    });
    tabs.appendChild(btn);
    if (active) {
      activeButton = btn;
      el("view-title").textContent = tab.name;
    }
  }

  for (const whisper of view.whispers) {
    const active = whisper.target === view.activeWhisperTarget;
    const btn = buildTabButton(whisper.displayName, active, state.unreadWhispers.get(whisper.target));
    btn.classList.add("whisper");
    btn.title = whisper.target;
    btn.insertBefore(buildAvatar({ avatarKey: whisper.avatarKey, displayName: whisper.displayName }, "mini-avatar"), btn.firstChild);

    const close = document.createElement("button");
    close.type = "button";
    close.className = "close";
    close.innerHTML = "&times;";
    close.setAttribute("aria-label", t("closeWhisper"));
    close.addEventListener("click", (ev) => {
      ev.stopPropagation();
      post("/api/view/whisper/close", { target: whisper.target });
    });
    btn.appendChild(close);

    btn.addEventListener("click", () => {
      if (!active) {
        post("/api/view/whisper", { target: whisper.target });
      }
    });
    addLongPress(btn, () => openWhisperTabSheet(whisper));
    whispers.appendChild(btn);
    if (active) {
      activeButton = btn;
      el("view-title").textContent = whisper.target;
    }
  }

  el("nav-whispers-title").hidden = view.whispers.length === 0;
  activeButton?.scrollIntoView({ block: "nearest", inline: "nearest" });
}

function addLongPress(target, action) {
  let timer = null;
  let fired = false;
  const cancel = () => {
    clearTimeout(timer);
    timer = null;
  };

  target.addEventListener("pointerdown", () => {
    fired = false;
    cancel();
    timer = setTimeout(() => {
      fired = true;
      navigator.vibrate?.(20);
      action();
    }, 500);
  });
  target.addEventListener("pointerup", cancel);
  target.addEventListener("pointerleave", cancel);
  target.addEventListener("pointercancel", cancel);
  target.addEventListener("contextmenu", (ev) => {
    ev.preventDefault();
    cancel();
    if (!fired) {
      action();
    }
  });
  target.addEventListener("click", (ev) => {
    if (fired) {
      ev.stopImmediatePropagation();
      ev.preventDefault();
      fired = false;
    }
  }, true);
}

function openWhisperTabSheet(whisper) {
  const content = openSheet(whisper.target, "whisper-tab");
  const list = document.createElement("div");
  list.className = "option-list";
  list.appendChild(option(ICONS.close, t("closeWhisper"), () => {
    closeSheet();
    post("/api/view/whisper/close", { target: whisper.target });
  }, "danger"));
  content.appendChild(list);
}

function plainText(msg) {
  return msg.segments.map((segment) => segment.text).join(" ");
}

function authorKey(msg) {
  return msg.avatarKey || msg.sender || msg.channelTag || "";
}

function sameDay(a, b) {
  return new Date(a).toDateString() === new Date(b).toDateString();
}

function isRepeat(a, b) {
  return a.sender === b.sender && a.channelTag === b.channelTag && plainText(a) === plainText(b);
}

function deriveItems() {
  const items = [];
  for (const msg of state.raw) {
    const last = items.length > 0 ? items[items.length - 1] : null;
    const divider = msg.sequence === state.dividerSeq;
    if (!divider && state.view?.collapseRepeats && last && isRepeat(last.msg, msg)) {
      last.count++;
      last.msg = msg;
      continue;
    }

    items.push({ msg, count: 1, divider, nodes: [] });
  }

  state.items = items;
}

function isContinuation(item, previous) {
  if (!previous || item.divider) {
    return false;
  }

  const grouping = state.view?.messenger || state.view?.groupMessages;
  if (!grouping) {
    return false;
  }

  const a = previous.msg;
  const b = item.msg;
  return authorKey(a) !== ""
    && authorKey(a) === authorKey(b)
    && (state.view?.messenger || a.channelTag === b.channelTag)
    && sameDay(a.timestampMs, b.timestampMs)
    && (b.timestampMs || 0) - (a.timestampMs || 0) < GROUP_WINDOW_MS;
}

function separator(text, extraClass) {
  const sep = document.createElement("div");
  sep.className = "sep" + (extraClass ? " " + extraClass : "");
  sep.textContent = text;
  return sep;
}

function formatDate(ms) {
  return new Date(ms).toLocaleDateString(lang() === "de" ? "de-DE" : "en-US", { weekday: "long", day: "numeric", month: "long", year: "numeric" });
}

function nodesFor(item, previous) {
  const nodes = [];
  const ts = item.msg.timestampMs || 0;
  if (state.view?.dateSeparators && ts > 0) {
    const needed = previous ? !sameDay(previous.msg.timestampMs || 0, ts) : !sameDay(Date.now(), ts);
    if (needed) {
      nodes.push(separator(formatDate(ts)));
    }
  }

  if (item.divider) {
    nodes.push(separator(t("newMessages"), "new"));
  }

  const continuation = nodes.length === 0 && isContinuation(item, previous);
  const row = state.view?.messenger ? buildMessengerRow(item, continuation) : buildClassicRow(item, continuation);
  if (state.searchTerm && !row.textContent.toLowerCase().includes(state.searchTerm)) {
    row.classList.add("search-hidden");
  }

  nodes.push(row);
  item.row = row;
  item.nodes = nodes;
  return nodes;
}

function rebuildList() {
  const list = el("message-list");
  const fragment = document.createDocumentFragment();
  let previous = null;
  for (const item of state.items) {
    for (const node of nodesFor(item, previous)) {
      fragment.appendChild(node);
    }

    previous = item;
  }

  list.textContent = "";
  list.appendChild(fragment);
  applySearch();
}

function appendLive(msg) {
  const wasAtBottom = isAtBottom();
  const last = state.items.length > 0 ? state.items[state.items.length - 1] : null;
  state.raw.push(msg);

  if (state.view?.collapseRepeats && last && isRepeat(last.msg, msg)) {
    last.count++;
    last.msg = msg;
    const replacement = state.view?.messenger ? buildMessengerRow(last, last.row.classList.contains("cont")) : buildClassicRow(last, last.row.classList.contains("cont"));
    last.row.replaceWith(replacement);
    last.nodes[last.nodes.length - 1] = replacement;
    last.row = replacement;
  } else {
    const item = { msg, count: 1, divider: false, nodes: [] };
    if (state.dividerArmed && state.dividerSeq === null && !msg.own) {
      item.divider = true;
      state.dividerSeq = msg.sequence;
      state.dividerArmed = false;
    }

    state.items.push(item);
    const list = el("message-list");
    for (const node of nodesFor(item, last)) {
      list.appendChild(node);
    }

    while (state.items.length > MAX_RENDERED_MESSAGES) {
      const removed = state.items.shift();
      for (const node of removed.nodes) {
        node.remove();
      }

      state.raw.splice(0, state.raw.indexOf(state.items[0].msg));
      state.hasMore = true;
    }
  }

  if (wasAtBottom || msg.own) {
    scrollToBottom(false);
  } else {
    state.newBelow++;
    updateJumpButton();
  }
}

function buildAvatar(msg, className) {
  const avatar = document.createElement("div");
  avatar.className = className || "avatar";
  const name = msg.displayName || msg.sender || msg.channelTag || "?";
  const initial = document.createElement("span");
  initial.className = "initial";
  initial.textContent = name.replace(/[^\p{L}\p{N}]/gu, "").slice(0, 1).toUpperCase() || "ℹ";
  avatar.appendChild(initial);

  if (msg.avatarKey) {
    const img = document.createElement("img");
    img.alt = "";
    img.loading = "lazy";
    img.src = "/api/avatar?key=" + encodeURIComponent(msg.avatarKey) + "&v=" + encodeURIComponent(msg.avatarVersion || "");
    if (msg.avatarCrop) {
      const [u0, v0, u1, v1] = msg.avatarCrop.split(",").map(Number);
      const w = Math.max(0.01, u1 - u0);
      const h = Math.max(0.01, v1 - v0);
      img.classList.add("cropped");
      img.style.width = (100 / w) + "%";
      img.style.height = (100 / h) + "%";
      img.style.left = (-u0 / w * 100) + "%";
      img.style.top = (-v0 / h * 100) + "%";
    }

    img.addEventListener("error", () => img.remove());
    avatar.appendChild(img);
  }

  return avatar;
}

function appendSegments(container, msg) {
  for (const segment of msg.segments) {
    const span = document.createElement("span");
    const isLink = segment.linkIndex !== null && segment.linkIndex !== undefined;
    span.className = "segment" + (isLink ? " link" : "");
    span.style.color = segment.colorCss;
    span.textContent = segment.text + " ";
    if (isLink) {
      span.addEventListener("click", (ev) => {
        ev.stopPropagation();
        post("/api/links/click", { sequence: msg.sequence, linkIndex: segment.linkIndex });
      });
    }

    container.appendChild(span);
  }
}

function span(className, text, color) {
  const node = document.createElement("span");
  node.className = className;
  node.textContent = text;
  if (color) {
    node.style.color = color;
  }

  return node;
}

function nameNode(msg, suffix) {
  const name = span("name", (msg.displayName || msg.sender || msg.channelTag) + (suffix || ""), msg.senderColorCss);
  name.title = msg.note || (msg.displayName && msg.sender && msg.displayName !== msg.sender ? msg.sender : "");
  if (msg.note) {
    name.appendChild(span("note-mark", "✎"));
  }

  return name;
}

function relationNode(msg) {
  if (!msg.relationIcon) {
    return null;
  }

  const node = span("relation", RELATION_ICONS[msg.relationIcon] || RELATION_ICONS.fc, msg.senderColorCss);
  node.title = t(msg.relationIcon === "favorite" ? "favorite" : msg.relationIcon === "friend" ? "friend" : "fc");
  return node;
}

function repeatNode(item) {
  if (item.count < 2) {
    return null;
  }

  const node = span("repeat", "×" + item.count);
  node.title = t("repeated", item.count);
  return node;
}

function finishRow(row, item) {
  const msg = item.msg;
  row.dataset.sequence = String(msg.sequence);
  if (msg.bookmarked) {
    row.classList.add("bookmarked");
  }

  if (msg.mention) {
    row.classList.add("mention");
  }

  row.addEventListener("click", () => openMessageSheet(item));
  return row;
}

function buildClassicRow(item, continuation) {
  const msg = item.msg;
  const row = document.createElement("div");
  row.className = "msg classic" + (continuation ? " cont" : "");

  if (state.view?.showTimestamps !== false) {
    row.appendChild(span("time", msg.time));
  }

  const repeat = repeatNode(item);
  if (repeat) {
    row.appendChild(repeat);
  }

  row.appendChild(span("tag", msg.channelTag + " ", msg.channelColorCss));
  const relation = relationNode(msg);
  if (relation) {
    row.appendChild(relation);
  }

  if (msg.sender || msg.displayName) {
    row.appendChild(nameNode(msg, ": "));
  }

  const text = span("text", "");
  appendSegments(text, msg);
  row.appendChild(text);
  return finishRow(row, item);
}

function buildMessengerRow(item, continuation) {
  const msg = item.msg;
  const row = document.createElement("div");
  row.className = "msg messenger" + (continuation ? " cont" : "");
  row.appendChild(buildAvatar(msg));

  const body = document.createElement("div");
  body.className = "body";
  if (!continuation) {
    const head = document.createElement("div");
    head.className = "head";
    const relation = relationNode(msg);
    if (relation) {
      head.appendChild(relation);
    }

    head.appendChild(nameNode(msg));
    if (msg.channelTag) {
      head.appendChild(span("pill", msg.channelTag.replace(/[[\]]/g, ""), msg.channelColorCss));
    }

    if (state.view?.showTimestamps !== false) {
      head.appendChild(span("time", msg.time));
    }

    body.appendChild(head);
  }

  const text = document.createElement("div");
  text.className = "text";
  const repeat = repeatNode(item);
  if (repeat) {
    text.appendChild(repeat);
  }

  appendSegments(text, msg);
  body.appendChild(text);
  row.appendChild(body);
  return finishRow(row, item);
}

function isAtBottom() {
  const list = el("message-list");
  return !list || list.scrollTop + list.clientHeight >= list.scrollHeight - BOTTOM_TOLERANCE_PX;
}

function scrollToBottom(smooth) {
  const list = el("message-list");
  list.scrollTo({ top: list.scrollHeight, behavior: smooth ? "smooth" : "auto" });
  state.newBelow = 0;
  updateJumpButton();
}

function updateJumpButton() {
  const button = el("jump-button");
  const show = !isAtBottom();
  button.hidden = !show;
  if (show) {
    button.textContent = state.newBelow > 0 ? "↓ " + t("jumpNew", state.newBelow) : "↓ " + t("jumpBottom");
    button.classList.toggle("has-new", state.newBelow > 0);
  }
}

function onListScroll() {
  const list = el("message-list");
  if (isAtBottom()) {
    state.newBelow = 0;
  }

  updateJumpButton();
  if (list.scrollTop < 120) {
    loadOlderMessages();
  }
}

async function loadOlderMessages() {
  if (state.loadingOlder || !state.hasMore || state.searchTerm) {
    return;
  }

  state.loadingOlder = true;
  const list = el("message-list");
  const indicator = document.createElement("div");
  indicator.className = "older-loading";
  indicator.textContent = "...";
  list.insertBefore(indicator, list.firstChild);

  try {
    const res = await fetch("/api/history/older", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ skip: state.raw.length, count: 50 }),
    });
    if (!res.ok) {
      return;
    }

    const body = await res.json();
    const before = list.scrollHeight - list.scrollTop;
    state.raw = body.messages.concat(state.raw);
    state.hasMore = body.hasMore;
    deriveItems();
    rebuildList();
    list.scrollTop = list.scrollHeight - before;
  } catch {
  } finally {
    indicator.remove();
    state.loadingOlder = false;
  }
}

function toggleSearch() {
  const bar = el("search-bar");
  const open = bar.hidden;
  bar.hidden = !open;
  el("search-button").classList.toggle("active", open);
  if (open) {
    el("search-input").focus();
  } else {
    el("search-input").value = "";
    state.searchTerm = "";
    applySearch();
    scrollToBottom(false);
  }
}

function applySearch() {
  let shown = 0;
  for (const item of state.items) {
    const match = !state.searchTerm || item.row.textContent.toLowerCase().includes(state.searchTerm);
    item.row.classList.toggle("search-hidden", !match);
    for (const node of item.nodes) {
      if (node !== item.row) {
        node.classList.toggle("search-hidden", state.searchTerm !== "");
      }
    }

    if (match) {
      shown++;
    }
  }

  el("search-count").textContent = state.searchTerm ? String(shown) : "";
}

function renderCompose() {
  const view = state.view;
  const chip = el("channel-button");
  chip.textContent = view?.channelTag || "...";
  chip.style.color = view?.channelColorCss || "";
  chip.title = view?.channelLabel || t("channel");
  el("compose-text").placeholder = view?.placeholder || "";
}

function onComposeInput() {
  const textarea = el("compose-text");
  textarea.style.height = "auto";
  textarea.style.height = `${Math.min(textarea.scrollHeight, COMPOSE_MAX_HEIGHT_PX)}px`;
  el("send-button").disabled = textarea.value.trim() === "";
}

async function trySend() {
  const textarea = el("compose-text");
  const text = textarea.value.trim();
  if (!text) {
    return;
  }

  textarea.value = "";
  onComposeInput();
  state.dividerArmed = false;
  await post("/api/send", { text }, { onError: showSendError });
}

function showSendError(message) {
  const banner = el("send-error");
  banner.textContent = message;
  banner.hidden = false;
  clearTimeout(state.sendErrorTimer);
  state.sendErrorTimer = setTimeout(() => {
    banner.hidden = true;
  }, 4_000);
}

async function post(path, body, options) {
  try {
    const res = await fetch(path, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(body),
    });

    if (!res.ok && options?.onError) {
      const errorBody = await res.json().catch(() => ({}));
      options.onError(errorBody.error || t("error"));
    }

    return res;
  } catch {
    options?.onError?.(t("noConnection"));
    return null;
  }
}

function openSheet(title, kind) {
  state.sheet = kind;
  el("sheet-title").textContent = title;
  const content = el("sheet-content");
  content.textContent = "";
  el("sheet").hidden = false;
  return content;
}

function closeSheet() {
  state.sheet = null;
  el("sheet").hidden = true;
}

function sectionTitle(text) {
  const h = document.createElement("h3");
  h.className = "section-title";
  h.textContent = text;
  return h;
}

function option(icon, label, onClick, extraClass, hint) {
  const btn = document.createElement("button");
  btn.type = "button";
  btn.className = "option" + (extraClass ? " " + extraClass : "");
  if (icon) {
    const iconNode = document.createElement("span");
    iconNode.className = "option-icon";
    iconNode.innerHTML = icon;
    btn.appendChild(iconNode);
  }

  btn.appendChild(document.createTextNode(label));
  if (hint) {
    btn.appendChild(span("hint", hint));
  }

  btn.addEventListener("click", onClick);
  return btn;
}

async function fetchChannelOptions() {
  try {
    const res = await fetch("/api/channels");
    if (!res.ok) {
      return;
    }

    state.channelOptions = await res.json();
    if (state.sheet === "channel") {
      renderChannelSheet();
    }
  } catch {
  }
}

function openChannelSheet() {
  openSheet(t("channel"), "channel");
  renderChannelSheet();
  fetchChannelOptions();
}

function selectChannel(channel, number) {
  post("/api/channel", { channel, number: number ?? null });
  closeSheet();
  el("compose-text").focus();
}

function channelChip(tag, label, color, active, onClick) {
  const btn = document.createElement("button");
  btn.type = "button";
  btn.className = "chip" + (active ? " active" : "");
  const tagNode = span("chip-tag", tag, color);
  btn.appendChild(tagNode);
  btn.appendChild(span("chip-label", label));
  btn.addEventListener("click", onClick);
  return btn;
}

function renderChannelSheet() {
  const content = el("sheet-content");
  content.textContent = "";
  const view = state.view;
  const options = state.channelOptions;

  content.appendChild(sectionTitle(t("whisper")));
  const row = document.createElement("div");
  row.className = "whisper-input";
  const input = document.createElement("input");
  input.type = "text";
  input.placeholder = "Name@World";
  input.maxLength = 100;
  const openButton = document.createElement("button");
  openButton.type = "button";
  openButton.textContent = t("open");
  const openWhisper = () => {
    const target = input.value.trim();
    if (target) {
      post("/api/view/whisper", { target });
      closeSheet();
    }
  };
  input.addEventListener("keydown", (ev) => {
    if (ev.key === "Enter") {
      ev.preventDefault();
      openWhisper();
    }
  });
  openButton.addEventListener("click", openWhisper);
  row.appendChild(input);
  row.appendChild(openButton);
  content.appendChild(row);

  const party = options?.partyMembers ?? [];
  if (party.length > 0) {
    const list = document.createElement("div");
    list.className = "party-list";
    for (const name of party) {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.textContent = name;
      btn.addEventListener("click", () => {
        post("/api/view/whisper", { target: name });
        closeSheet();
      });
      list.appendChild(btn);
    }

    content.appendChild(list);
  }

  const channels = options?.channels ?? [];
  if (channels.length > 0) {
    content.appendChild(sectionTitle(t("channels")));
    const grid = document.createElement("div");
    grid.className = "chip-grid";
    for (const channel of channels) {
      grid.appendChild(channelChip(channel.tag, channel.label, channel.colorCss, view?.channel === channel.id, () => selectChannel(channel.id)));
    }

    content.appendChild(grid);
  }

  appendNumbered(content, t("cwls"), "CrossWorldLinkshell", "CWLS", options?.crossWorldLinkshells ?? [], view?.crossWorldLinkshellNumber);
  appendNumbered(content, t("linkshells"), "Linkshell", "LS", options?.linkshells ?? [], view?.linkshellNumber);
}

function appendNumbered(content, title, channel, prefix, entries, activeNumber) {
  if (entries.length === 0) {
    return;
  }

  content.appendChild(sectionTitle(title));
  const grid = document.createElement("div");
  grid.className = "chip-grid";
  for (const entry of entries) {
    const active = state.view?.channel === channel && activeNumber === entry.number;
    grid.appendChild(channelChip(`[${prefix}${entry.number}]`, entry.name, entry.colorCss, active, () => selectChannel(channel, entry.number)));
  }

  content.appendChild(grid);
}

function openMenuSheet() {
  const content = openSheet(t("menu"), "menu");
  const list = document.createElement("div");
  list.className = "option-list";
  list.appendChild(option(ICONS.bookmark, t("bookmarks"), openBookmarkList));
  content.appendChild(list);

  content.appendChild(sectionTitle(t("theme")));
  const current = readStored(THEME_KEY, "game");
  const themes = document.createElement("div");
  themes.className = "chip-grid";
  for (const theme of THEMES) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "chip" + (theme.id === current ? " active" : "");
    const swatch = document.createElement("span");
    swatch.className = "swatch";
    swatch.style.background = theme.bg;
    swatch.style.borderColor = theme.accent;
    btn.appendChild(swatch);
    btn.appendChild(span("chip-label", t("themes")[theme.id]));
    btn.addEventListener("click", () => {
      writeStored(THEME_KEY, theme.id);
      applyAppearance();
      openMenuSheet();
    });
    themes.appendChild(btn);
  }

  content.appendChild(themes);

  content.appendChild(sectionTitle(t("textSize")));
  const sizes = document.createElement("div");
  sizes.className = "segmented";
  const currentSize = readStored(FONT_KEY, "m");
  for (const id of Object.keys(FONT_SIZES)) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.textContent = t("sizes")[id];
    btn.className = id === currentSize ? "active" : "";
    btn.addEventListener("click", () => {
      writeStored(FONT_KEY, id);
      applyAppearance();
      openMenuSheet();
    });
    sizes.appendChild(btn);
  }

  content.appendChild(sizes);

  content.appendChild(sectionTitle(t("notifications")));
  content.appendChild(toggle(t("sound"), NOTIFY_SOUND_KEY));
  if (navigator.vibrate) {
    content.appendChild(toggle(t("vibrate"), NOTIFY_VIBRATE_KEY));
  }

  const bottom = document.createElement("div");
  bottom.className = "option-list";
  bottom.style.marginTop = "12px";
  bottom.appendChild(option(ICONS.logout, t("logout"), logout, "danger"));
  content.appendChild(bottom);
}

function toggle(text, key) {
  const label = document.createElement("label");
  label.className = "toggle";
  label.appendChild(document.createTextNode(text));
  const input = document.createElement("input");
  input.type = "checkbox";
  input.checked = readFlag(key, true);
  input.addEventListener("change", () => {
    writeStored(key, input.checked ? "1" : "0");
    if (input.checked) {
      unlockAudio();
    }
  });
  label.appendChild(input);
  return label;
}

function openMessageSheet(item) {
  if (window.getSelection()?.toString()) {
    return;
  }

  const msg = item.msg;
  const content = openSheet(msg.displayName || msg.sender || msg.channelTag, "message");
  const preview = document.createElement("p");
  preview.className = "preview";
  preview.textContent = plainText(msg);
  content.appendChild(preview);

  if (msg.note) {
    content.appendChild(sectionTitle(t("yourNote")));
    const note = document.createElement("p");
    note.className = "note";
    note.textContent = msg.note;
    content.appendChild(note);
  }

  const list = document.createElement("div");
  list.className = "option-list";

  if (msg.canReply) {
    const label = msg.isWhisper ? t("replyWhisper") : t("reply");
    list.appendChild(option(ICONS.reply, label, async () => {
      closeSheet();
      await post("/api/reply", { sequence: msg.sequence }, { onError: showSendError });
      el("compose-text").focus();
    }, null, msg.isWhisper ? "" : msg.channelTag));
  }

  if (msg.whisperTarget && !msg.isWhisper) {
    list.appendChild(option(ICONS.whisper, t("whisperTo", msg.displayName || msg.sender), async () => {
      closeSheet();
      await post("/api/view/whisper", { target: msg.whisperTarget }, { onError: showSendError });
      el("compose-text").focus();
    }));
  }

  list.appendChild(option(ICONS.bookmark, msg.bookmarked ? t("removeBookmark") : t("bookmark"), async () => {
    closeSheet();
    const res = await post("/api/bookmark", { sequence: msg.sequence }, { onError: showSendError });
    if (res?.ok) {
      const body = await res.json().catch(() => ({}));
      msg.bookmarked = !!body.bookmarked;
      item.row.classList.toggle("bookmarked", msg.bookmarked);
    }
  }));

  list.appendChild(option(ICONS.copy, t("copy"), () => {
    const sender = msg.displayName || msg.sender;
    navigator.clipboard?.writeText((sender ? sender + ": " : "") + plainText(msg)).catch(() => {});
    closeSheet();
  }));

  content.appendChild(list);
}

async function openBookmarkList() {
  const content = openSheet(t("bookmarks"), "bookmarks");
  content.appendChild(span("empty", "..."));

  let bookmarks = [];
  try {
    const res = await fetch("/api/bookmarks");
    bookmarks = res.ok ? await res.json() : [];
  } catch {
  }

  if (state.sheet !== "bookmarks") {
    return;
  }

  content.textContent = "";
  if (bookmarks.length === 0) {
    const empty = document.createElement("p");
    empty.className = "empty";
    empty.textContent = t("noBookmarks");
    content.appendChild(empty);
    return;
  }

  for (const bookmark of bookmarks) {
    const entry = document.createElement("div");
    entry.className = "bookmark";
    const head = document.createElement("div");
    head.className = "bookmark-head";
    head.appendChild(span("time", bookmark.time));
    head.appendChild(span("tag", bookmark.channelTag, bookmark.channelColorCss));
    if (bookmark.sender) {
      head.appendChild(span("name", bookmark.sender, bookmark.channelColorCss));
    }

    const remove = document.createElement("button");
    remove.type = "button";
    remove.className = "remove";
    remove.innerHTML = "&times;";
    remove.title = t("removeBookmark");
    remove.addEventListener("click", async () => {
      await post("/api/bookmark/remove", { key: bookmark.key });
      entry.remove();
      for (const item of state.items) {
        if (item.msg.bookmarked && plainText(item.msg).includes(bookmark.text)) {
          item.msg.bookmarked = false;
          item.row.classList.remove("bookmarked");
        }
      }
    });
    head.appendChild(remove);
    entry.appendChild(head);

    const text = document.createElement("p");
    text.className = "bookmark-text";
    text.textContent = bookmark.text;
    entry.appendChild(text);
    content.appendChild(entry);
  }
}

main();
