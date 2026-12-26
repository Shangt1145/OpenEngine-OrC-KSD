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
  window.collectionStore = snapshot ? {
    cards: async () => snapshot,
    decks: async () => ({decks:read()}),
    art: id => snapshot.images[id],
    save: async (name,cardIds) => write([...read().filter(d=>d.name!==name),{name,cardIds,filePath:name}]),
    remove: async id => write(read().filter(d=>d.filePath!==id))
  } : {
    cards: () => cardRequest ??= api('cards').catch(error => {cardRequest=null;throw error;}),
    decks: () => deckRequest ??= api('decks').catch(error => {deckRequest=null;throw error;}),
    art: id => '/api/art/' + encodeURIComponent(id),
    save: (name,ids) => api('deck/save?name='+encodeURIComponent(name)+'&cards='+encodeURIComponent(ids.join(','))).then(refreshDecks),
    remove: id => api('deck/delete?file='+encodeURIComponent(id)).then(refreshDecks),
    invalidateDecks: () => {deckRequest=null;}
  };
})();
