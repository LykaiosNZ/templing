// Saves a file to the user's device (Services/Downloads.cs).
// data: a string, or UTF-8 bytes (a backup), which Blazor passes as they are
export function download(filename, data, mime) {
    const blob = new Blob([data], { type: mime || 'text/plain' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url; a.download = filename;
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}
