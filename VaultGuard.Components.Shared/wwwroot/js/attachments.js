// Vault Guard: hands a decrypted attachment to the browser as a download. Loaded as an ES module from
// _content/VaultGuard.Components.Shared/js/attachments.js. The object URL is revoked straight away.
export async function download(fileName, contentType, streamRef) {
  const buffer = await streamRef.arrayBuffer();
  const url = URL.createObjectURL(new Blob([buffer], { type: contentType || 'application/octet-stream' }));
  try {
    const a = document.createElement('a');
    a.href = url;
    a.download = fileName || 'file';
    a.rel = 'noopener';
    document.body.appendChild(a);
    a.click();
    a.remove();
  } finally {
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
}
