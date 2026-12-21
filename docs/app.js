async function setLatestDownload() {
  const response = await fetch(
    "https://api.github.com/repos/omerbayram1/GAME-OF-DOSTLAR/releases/latest");
  if (!response.ok)
    return;
  const release = await response.json();
  const setup = release.assets.find(asset =>
    /^GL-Performance-Suite-\d+\.\d+\.\d+\.exe$/i.test(asset.name));
  if (!setup)
    return;
  const link = document.querySelector("#download");
  link.href = setup.browser_download_url;
  link.textContent = `Download ${setup.name}`;
}

setLatestDownload();
