// Wählt die Sprache und startet damit die Webseite. Dieselbe Regel steht in src/Toolbox.Texts/Languages.cs: die erste Sprache aus der
// Liste des Browsers, die es gibt, sonst Englisch. Blazor allein nähme nur den ersten Eintrag.
window.toolbox = window.toolbox || {};

(() => {
    const known = /^(en|de)(?:-[a-z]{4})?(?:-([a-z]{2}))?(?:-.*)?$/i;
    const match = navigator.languages.map(tag => known.exec(tag)).find(found => found);
    const language = match ? match[1].toLowerCase() + (match[2] ? `-${match[2].toUpperCase()}` : '') : 'en';
    const german = language.startsWith('de');

    // Gehört in jede Anfrage. Was der Browser selbst schickt, kann davon abweichen, und dann stünden zwei Sprachen auf einer Seite.
    toolbox.language = language;
    toolbox.say = (english, inGerman) => german ? inGerman : english;

    document.documentElement.lang = language;
    for (const element of document.querySelectorAll('[data-de]'))
        if (german)
            element.textContent = element.dataset.de;
    Blazor.start({ applicationCulture: language });
})();
