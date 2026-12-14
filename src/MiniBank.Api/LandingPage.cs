using System.Net;
using MiniBank.Api.Security;

namespace MiniBank.Api;

/// <summary>
/// The page served at "/": what MiniBank is, where its code lives, and how to try the API
/// with the demo logins. The logins come from configuration (DemoUsers), never from this file.
/// </summary>
public static class LandingPage
{
    public const string RepositoryUrl = "https://github.com/dopewevmond/minibank";

    public static string Render(DemoUserOptions demoUsers, bool openApiEnabled)
    {
        static string E(string? value) =>
            string.IsNullOrEmpty(value) ? "<em>not configured</em>" : WebUtility.HtmlEncode(value);

        var docsStep = openApiEnabled
            ? """<li>Open the <a href="/scalar/v1">interactive API reference</a>. Every request below can be sent from there.</li>"""
            : """<li>Use any HTTP client (curl, Postman). The interactive API reference is turned off on this deployment.</li>""";

        return $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>MiniBank API</title>
              <style>
                body { font-family: system-ui, -apple-system, "Segoe UI", sans-serif; line-height: 1.55; color: #1f2933; max-width: 46rem; margin: 2.5rem auto; padding: 0 1.25rem; }
                h1 { margin-bottom: .25rem; }
                h2 { margin-top: 2rem; font-size: 1.2rem; }
                code { font-family: ui-monospace, SFMono-Regular, Menlo, monospace; font-size: .9em; background: #f1f3f5; padding: .1rem .3rem; border-radius: 4px; }
                table { border-collapse: collapse; width: 100%; }
                th, td { text-align: left; padding: .45rem .6rem; border-bottom: 1px solid #e4e7eb; }
                li { margin-bottom: .45rem; }
                .muted { color: #616e7c; font-size: .9rem; }
                a { color: #0b5cad; }
              </style>
            </head>
            <body>
              <h1>MiniBank API</h1>
              <p class="muted">Source code: <a href="{{RepositoryUrl}}" target="_blank" rel="noopener noreferrer">{{RepositoryUrl}}</a></p>

              <p>MiniBank is a small banking REST API built with .NET 10, PostgreSQL and ActiveMQ Artemis.
              It manages customers, accounts, deposits, withdrawals and transaction history. Money transfers
              are asynchronous: the API accepts a transfer straight away (<code>202 Accepted</code>), a background
              processor settles it from a message queue inside a database transaction, and the outcome is
              published to audit and notification consumers. Transfers are idempotent, and messages that keep
              failing end up in a dead-letter queue.</p>

              <h2>Demo logins</h2>
              <table>
                <tr><th>Role</th><th>Email</th><th>Password</th></tr>
                <tr><td>Customer</td><td><code>{{E(demoUsers.CustomerEmail)}}</code></td><td><code>{{E(demoUsers.CustomerPassword)}}</code></td></tr>
                <tr><td>Admin</td><td><code>{{E(demoUsers.AdminEmail)}}</code></td><td><code>{{E(demoUsers.AdminPassword)}}</code></td></tr>
              </table>
              <p class="muted">The customer owns the demo accounts <code>1000000001</code> and <code>1000000002</code>.
              The admin can see and change everything. The data is shared with everyone trying the demo.</p>

              <h2>How to test it</h2>
              <ol>
                {{docsStep}}
                <li>Log in with <code>POST /api/v1/auth/login</code> and the body
                  <code>{"email": "...", "password": "..."}</code>, using one of the logins above.
                  Copy <code>accessToken</code> from the response.</li>
                <li>Send it with every other request as <code>Authorization: Bearer &lt;accessToken&gt;</code>
                  (in the API reference, paste it under Authentication).</li>
                <li>As the customer, check a balance with <code>GET /api/v1/accounts/1000000001</code>.</li>
                <li>Send money with <code>POST /api/v1/transfers</code>, an <code>Idempotency-Key</code> header
                  set to any new UUID, and the body
                  <code>{"sourceAccount": "1000000001", "targetAccount": "1000000002", "amount": 25.00, "currency": "GHS", "narration": "Test"}</code>.
                  Then poll <code>GET /api/v1/transfers/{reference}</code> until it is <code>COMPLETED</code>.
                  Sending the same request again with the same key returns the same transfer instead of a new one.</li>
                <li>Try a transfer larger than the balance: it ends as <code>FAILED</code> with an insufficient-funds code,
                  and no money moves.</li>
                <li>As the admin, create customers and accounts, look at any account, or freeze one with
                  <code>PATCH /api/v1/accounts/{accountNumber}/status</code> and the body <code>{"status": "FROZEN"}</code>.</li>
              </ol>

              <p class="muted">Status: <a href="/health/ready">/health/ready</a> · Build: <a href="/version">/version</a></p>
            </body>
            </html>
            """;
    }
}
