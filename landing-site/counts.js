// The home page's star and download counts, live from GitHub. If it can't be asked, the numbers in index.html stay.
const repo = 'https://api.github.com/repos/sammyZi/Watchly';
const ask = path => fetch(repo + path).then(r => r.ok ? r.json() : Promise.reject(r.status));
const show = (id, text) => { document.getElementById(id).textContent = text; };
const say = n => n.toLocaleString('en');
// GitHub forgets a deleted release's downloads. What was noted of those before 2.3.0: 145 in all on 26 October 2026,
// hours before they were reset to 3; and 950 on 8 November, when 2.3.0 had at most 284 of them and 2.4.0 was half an
// hour old. 142 + 666, less room for 2.4.0's first half hour: a floor, so the total is shown with a plus.
// And 17 of the LG, Samsung, Linux and Mac files of 2.5.0, replaced on 24 December, then 95 of its Windows, LG and
// Samsung files, replaced again that evening, and 9 of the LG and Samsung ones, replaced on 25 December. And 21 of the
// Android files of 2.5.1, replaced that same day.
const deleted = 892;

function count() {
  ask('').then(r => show('stars', say(r.stargazers_count))).catch(() => {});
  // ponytail: the newest 100 releases; page through them if there are ever more.
  ask('/releases?per_page=100')
    .then(all => show('downloads', say(all.flatMap(r => r.assets).reduce((sum, a) => sum + a.download_count, deleted)) + '+'))
    .catch(() => {});
}
count();
// And while the page stays open. GitHub answers 60 questions an hour from one address; this is 24.
setInterval(() => { if (!document.hidden) count(); }, 5 * 60 * 1000);
