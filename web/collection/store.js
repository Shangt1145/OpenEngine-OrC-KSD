(() => {
  const snapshot = window.orcSnapshot;
  const key = 'orc.collection.decks.v1';
  const read = () => JSON.parse(localStorage.getItem(key) || '[]');
  const write = decks => {
    localStorage.setItem(key, JSON.stringify(decks));
    return {ok:true, decks};
  };
  async function api(path) {
    const response = await fetch('/api/' + path, {cache:'no-store'});
    let data = null;
    try { data = await response.json(); } catch (_) { }
    if (!response.ok) {
      throw new Error((data && data.error) ? data.error : '读取失败 ' + response.status);
    }
    return data;
  }
  let cardRequest;
  let deckRequest;
  const refreshDecks = result => {
    deckRequest = Promise.resolve({decks:result.decks});
    return result;
  };
  const nativeHost = () => (window.OrcHost && typeof window.OrcHost === 'object') ? window.OrcHost : null;
  const mergeDecks = (local, remote) => {
    const map = new Map();
    for (const d of local) map.set(d.name, d);
    for (const d of remote) {
      if (!d || !d.name) continue;
      const prev = map.get(d.name);
      map.set(d.name, { name: d.name, cardIds: Array.isArray(d.cardIds) ? d.cardIds : [], filePath: (prev && prev.filePath) || d.filePath || d.name });
    }
    return Array.from(map.values());
  };
  const toCollectionCard = (c, images, prev) => {
    const id = String(c.cardId || c.id || '');
    const type = c.type === 'order' ? 'order' : c.type === 'counter' ? 'counter' : 'unit';
    return {
      id,
      name: c.name || id,
      type,
      faction: c.faction || '',
      cost: c.cost == null ? 0 : c.cost,
      op: c.operationCost == null ? null : c.operationCost,
      unit: c.unitType || (prev && prev.unit) || null,
      rarity: c.rarity || (prev && prev.rarity) || '',
      traits: Array.isArray(c.keywords) ? c.keywords : ((prev && prev.traits) || []),
      attack: c.attack == null ? null : c.attack,
      defense: c.defense == null ? null : c.defense,
      text: c.text || '',
      set: c.set || (prev && prev.set) || '',
      origin: c.origin || '',
      art: Boolean((images && images[id]) || (prev && prev.art && c.origin === '官方')),
    };
  };
  const mergeHostCards = base => {
    const host = nativeHost();
    if (!host || typeof host.getCardPool !== 'function') return base;
    try {
      const res = JSON.parse(String(host.getCardPool()));
      if (!res || !res.ok || !Array.isArray(res.cards)) return base;
      const images = base.images || {};
      const byId = new Map((base.cards || []).map(c => [c.id, c]));
      for (const raw of res.cards) {
        const id = String(raw.cardId || raw.id || '');
        if (!id) continue;
        byId.set(id, toCollectionCard(raw, images, byId.get(id)));
      }
      const cards = Array.from(byId.values());
      return Object.assign({}, base, { total: cards.length, cards });
    } catch (_) {
      return base;
    }
  };
  window.collectionStore = snapshot ? {
    cards: async () => mergeHostCards(snapshot),
    decks: async () => {
      const local = read();
      const host = nativeHost();
      if (host && typeof host.getDecks === 'function') {
        try {
          const res = JSON.parse(String(host.getDecks()));
          if (res && res.ok && Array.isArray(res.decks)) {
            const merged = mergeDecks(local, res.decks);
            write(merged);
            return {decks:merged};
          }
        } catch (_) { /* fall back to local */ }
      }
      return {decks:local};
    },
    art: id => snapshot.images[id],
    save: async (name,cardIds) => {
      const result = write([...read().filter(d=>d.name!==name),{name,cardIds,filePath:name}]);
      const host = nativeHost();
      if (host && typeof host.saveDeck === 'function') {
        try { host.saveDeck(name, JSON.stringify(cardIds)); } catch (_) { /* keep local copy */ }
      }
      return result;
    },
    remove: async id => {
      const host = nativeHost();
      if (host && typeof host.deleteDeck === 'function') {
        try {
          const deck = read().find(d => d.filePath === id);
          host.deleteDeck(deck && deck.filePath && deck.filePath !== deck.name ? deck.filePath : id);
        } catch (_) { /* ignore */ }
      }
      return write(read().filter(d=>d.filePath!==id));
    },
    aiDecks: async () => ({ ok: true, decks: [], active: '' }),
    saveAi: async () => ({ ok: false, error: '当前环境不支持 AI 对手卡组' }),
    removeAi: async () => ({ ok: false, error: '当前环境不支持 AI 对手卡组' }),
    setActiveAi: async () => ({ ok: false, error: '当前环境不支持 AI 对手卡组' }),
  } : {
    cards: () => cardRequest ??= api('cards').catch(error => {cardRequest=null;throw error;}),
    decks: () => deckRequest ??= api('decks').catch(error => {deckRequest=null;throw error;}),
    art: id => '/api/art/' + encodeURIComponent(id),
    save: (name,ids) => api('deck/save?name='+encodeURIComponent(name)+'&cards='+encodeURIComponent(ids.join(','))).then(refreshDecks),
    remove: id => api('deck/delete?file='+encodeURIComponent(id)).then(refreshDecks),
    aiDecks: () => api('ai-decks'),
    saveAi: (name,ids) => api('ai-deck/save?name='+encodeURIComponent(name)+'&cards='+encodeURIComponent(ids.join(','))),
    removeAi: id => api('ai-deck/delete?file='+encodeURIComponent(id)),
    setActiveAi: id => api('ai-deck/active?file='+encodeURIComponent(id||'')),
    invalidateDecks: () => {deckRequest=null;}
  };
})();
