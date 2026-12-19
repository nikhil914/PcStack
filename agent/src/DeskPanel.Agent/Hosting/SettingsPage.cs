namespace DeskPanel.Agent.Hosting;

internal static class SettingsPage
{
    public static string Render(int lanPort) => $$"""
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <title>DeskPanel</title>
          <style>
            body { font-family: Segoe UI, sans-serif; background:#0b0d10; color:#e8edf2; margin:40px; max-width:720px; }
            img { background:#fff; padding:12px; border-radius:12px; }
            code { font-size:32px; letter-spacing:0.2em; }
            button { margin-top:16px; padding:8px 14px; }
            .muted { color:#9fb0c0; }
            .hidden { display:none; }
            a { color:#8ec8ff; }
          </style>
        </head>
        <body>
          <h1>DeskPanel</h1>
          <section id="idle">
            <p>Scan this QR code with the DeskPanel app on your phone. The code changes every few minutes.</p>
            <img id="qr" src="/api/v1/pair/qr.png" alt="Pairing QR code" width="240" height="240" />
          </section>
          <section id="pending" class="hidden" aria-live="polite">
            <p><strong id="phone"></strong> wants to pair. Check that the phone shows the same code.</p>
            <code id="code"></code>
            <p class="muted" id="phoneState"></p>
            <form method="post" action="/pair/confirm-ui">
              <input type="hidden" name="sessionId" id="sessionId" />
              <button type="submit">Confirm on this PC</button>
            </form>
            <form method="post" action="/pair/cancel-ui">
              <button type="submit">Cancel</button>
            </form>
          </section>
          <p><a href="/editor">Open layout editor</a></p>
          <form method="post" action="/setup/firewall">
            <button type="submit">Add Windows Firewall rule for port {{lanPort}} (private networks)</button>
          </form>
          <script>
            const idle = document.getElementById('idle');
            const pending = document.getElementById('pending');
            async function refresh() {
              try {
                const response = await fetch('/api/v1/pair/status', { cache: 'no-store' });
                const status = await response.json();
                idle.classList.toggle('hidden', status.pending);
                pending.classList.toggle('hidden', !status.pending);
                if (status.pending) {
                  document.getElementById('phone').textContent = status.phoneName || 'A phone';
                  document.getElementById('code').textContent = status.verificationCode;
                  document.getElementById('sessionId').value = status.sessionId;
                  document.getElementById('phoneState').textContent =
                    status.phoneConfirmed ? 'The phone is waiting for you.' : 'Waiting for the phone.';
                }
              } catch (e) {
              }
            }
            setInterval(refresh, 2000);
            setInterval(() => { document.getElementById('qr').src = '/api/v1/pair/qr.png?t=' + Date.now(); }, 60000);
            refresh();
          </script>
        </body>
        </html>
        """;
}
