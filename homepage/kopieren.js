{
  for (const k of document.querySelectorAll('[data-kopie]')) {
    const alt = k.textContent;
    k.addEventListener('click', async () => {
      const ziel = document.getElementById(k.dataset.kopie);
      try { await navigator.clipboard.writeText(ziel.textContent); k.textContent = 'Kopiert'; }
      catch { getSelection().selectAllChildren(ziel); k.textContent = 'Markiert, jetzt Strg+C'; }
      setTimeout(() => k.textContent = alt, 2500);
    });
  }
}
