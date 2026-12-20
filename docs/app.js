const repository = "omerbayram1/GAME-OF-DOSTLAR";
const releasesUrl = `https://api.github.com/repos/${repository}/releases`;

const status = document.getElementById("status");
const releaseTitle = document.getElementById("release-title");
const releaseDate = document.getElementById("release-date");
const downloadLink = document.getElementById("download-link");
const releaseList = document.getElementById("release-list");

function formatDate(value) {
  if (!value) return "";
  return new Intl.DateTimeFormat("tr-TR", {
    day: "numeric",
    month: "long",
    year: "numeric"
  }).format(new Date(value));
}

function createReleaseRow(release) {
  const row = document.createElement("div");
  row.className = "release-row";

  const details = document.createElement("div");
  const title = document.createElement("strong");
  title.textContent = release.name || release.tag_name;
  const date = document.createElement("span");
  date.textContent = formatDate(release.published_at);
  details.append(title, date);

  const packageAsset = (release.assets || []).find((asset) =>
    asset.name === "GameOfDOSTLAR-win-x64.zip");
  const link = document.createElement("a");
  link.textContent = packageAsset ? "ZIP indir" : "Sürümü aç";
  link.href = packageAsset?.browser_download_url || release.html_url;
  link.rel = "noopener";

  row.append(details, link);
  return row;
}

async function loadReleases() {
  try {
    const response = await fetch(releasesUrl, {
      headers: { Accept: "application/vnd.github+json" }
    });
    if (!response.ok) throw new Error(`GitHub API: ${response.status}`);

    const releases = await response.json();
    if (!Array.isArray(releases) || releases.length === 0) {
      throw new Error("Yayınlanmış sürüm bulunamadı");
    }

    const latest = releases[0];
    const packageAsset = (latest.assets || []).find((asset) =>
      asset.name === "GameOfDOSTLAR-win-x64.zip");

    status.textContent = `Güncel: ${latest.tag_name}`;
    releaseTitle.textContent = latest.name || `GameOfDOSTLAR ${latest.tag_name}`;
    releaseDate.textContent = formatDate(latest.published_at);
    downloadLink.href = packageAsset?.browser_download_url || latest.html_url;

    releaseList.replaceChildren();
    releases.slice(0, 10).forEach((release) => {
      releaseList.append(createReleaseRow(release));
    });
  } catch (error) {
    status.textContent = "GitHub sürümleri kullanılıyor";
    releaseList.replaceChildren();
    const message = document.createElement("p");
    message.className = "muted";
    message.textContent = "Sürüm geçmişi şu anda yüklenemedi.";
    releaseList.append(message);
  }
}

loadReleases();
