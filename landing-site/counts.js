// The home page's star and download counts, live from GitHub. If it can't be asked, the numbers in index.html stay.
const repo = 'https://api.github.com/repos/sammyZi/Watchly';
const ask = path => fetch(repo + path).then(r => r.ok ? r.json() : Promise.reject(r.status));
const show = (id, n) => { if (n > 0) document.getElementById(id).textContent = n.toLocaleString('en'); };

ask('').then(r => show('stars', r.stargazers_count)).catch(() => {});
// ponytail: the newest 100 releases; page through them if there are ever more.
ask('/releases?per_page=100')
  .then(all => show('downloads', all.flatMap(r => r.assets).reduce((sum, a) => sum + a.download_count, 0)))
  .catch(() => {});
