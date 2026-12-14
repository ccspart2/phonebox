import { h, bridge, haptic, toast, t, en } from '../main.js';
import { W } from '../registry.js';

// ---------------------------------------------------------------- the phone's own music: its play queue (#1638)
// The Android app reads the queue that the phone's music app (Symfonium, for one) publishes on its media session, with the
// same notification access as the phone's music in Now playing (PhoneMediaMonitor.kt). Like that song, the queue stays on
// the phone: it is read through the bridge, never from the agent, and kept only in this widget (not in D.state, which
// Custom HTML widgets see). The panel asks only while the widget is on a visible page: emit() sends ticks to those alone.
const READ_EVERY_MS = 2000;

W['phone-queue'] = {
  needs: ['tick'],
  create(box, { o }) {
    box.classList.add('control-deck');
    const root = h('div', 'deck-list sq');
    box.append(h('div', 'w-title', o.title || en('Phone queue')), root);
    let destroyed = false, raw = undefined, readAt = -1e9, shownActive = null, again = 0;

    const available = () => !!(bridge && bridge.phoneQueue && bridge.phoneQueuePlay);

    const message = (text, ...extra) => root.replaceChildren(h('div', 'deck-empty', text, ...extra));

    // The switch is off: say where it is, with a button to it when this app has one (the overview's Phone music).
    const off = () => {
      if (!bridge?.openPhoneMedia) return message(t('pq.off'));
      const open = h('button', 'deck-button pq-open', t('panel.phoneMusic'));
      open.type = 'button';
      open.onclick = () => { haptic(); bridge.openPhoneMedia(); };
      message(t('pq.off'), h('br'), open);
    };

    const play = (item) => {
      haptic();
      let ok = false;
      try { ok = bridge.phoneQueuePlay(String(item.id)) === true; } catch (_) { ok = false; }
      if (!ok) toast(t('pq.failed'), 'err');
      // the app answers on its own time: read again soon, and once more in case the first reading came too early
      clearTimeout(again);
      readAt = -1e9;
      again = setTimeout(() => { if (!destroyed) { read(); again = setTimeout(() => { if (!destroyed) read(); }, 1500); } }, 500);
    };

    const render = (q) => {
      const items = Array.isArray(q.items) ? q.items : [];
      const cur = h('div', 'sq-now' + (q.playing ? ' playing' : ''),
        h('div', 'sq-txt', h('div', 'sq-label', q.app ? `${t('w.nowPlaying')} · ${q.app}` : t('w.nowPlaying')),
          h('div', 'sq-name', q.title || ''), q.artist ? h('div', 'sq-artist', q.artist) : null));
      if (!items.length) {
        root.replaceChildren(cur, h('div', 'deck-empty', t('pq.noQueue')));
        shownActive = null;
        return;
      }
      let activeEl = null;
      const rows = items.map((item) => {
        const active = q.active != null && String(item.id) === q.active;
        const b = h('button', 'sq-item' + (active ? ' active' : ''),
          h('div', 'sq-txt', h('div', 'sq-name', item.title || '—'), item.artist ? h('div', 'sq-artist', item.artist) : null));
        b.type = 'button';
        b.dataset.id = String(item.id);
        b.setAttribute('aria-label', (item.title || '—') + (item.artist ? ' · ' + item.artist : ''));
        if (active) { b.setAttribute('aria-current', 'true'); activeEl = b; }
        b.onclick = () => play(item);
        return b;
      });
      root.replaceChildren(cur, h('div', 'sq-head', q.queueTitle || t('pq.queue')), ...rows);
      // bring the playing track into view when it changes, by scrolling the list itself (never the page around it)
      if (activeEl && q.active !== shownActive) root.scrollTop = Math.max(0, activeEl.offsetTop - root.offsetTop - 60);
      shownActive = q.active ?? null;
    };

    const read = () => {
      readAt = performance.now();
      if (!available()) {
        if (raw === 'unavailable') return;
        raw = 'unavailable';
        // No bridge at all: a browser. A bridge without the queue calls: an app from before this widget.
        return message(bridge ? t('pq.updateApp') : t('pq.needsApp'));
      }
      let text;
      try { text = String(bridge.phoneQueue() ?? 'null'); } catch (_) { text = 'null'; }
      if (text === raw) return;
      // a finger on the list: keep it as it is until the next reading, so a tap lands on the track that was under it
      if (root.querySelector(':active')) return;
      raw = text;
      let q = null;
      try { q = JSON.parse(text); } catch (_) { q = null; }
      if (!q || typeof q !== 'object') { shownActive = null; return off(); }
      if (q.none) { shownActive = null; return message(t('pq.nothing')); }
      render(q);
    };

    read();
    return {
      update: () => { if (!destroyed && performance.now() - readAt >= READ_EVERY_MS) read(); },
      destroy: () => { destroyed = true; clearTimeout(again); },
    };
  },
};
