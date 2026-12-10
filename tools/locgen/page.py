"""Builds packaging/website/folders/index.html from locations.json (written by `dotnet run -- locations.json`).

Run both after changing KnownLocations, so the public list always matches what the app does.
"""
import html, json, os, sys

src, site = sys.argv[1], sys.argv[2]
rows = json.load(open(src, encoding='utf-8'))
# Some templates are built from the Windows user name (Bazel's _bazel_<name>); never publish this PC's.
user = os.environ.get('USERNAME', '')
for r in rows:
    if user and user.lower() in (r['PathTemplate'] or '').lower():
        r['PathTemplate'] = r['PathTemplate'].replace(user, '%UserName%')

template = open(os.path.join(site, 'docker-disk-space', 'index.html'), encoding='utf-8').read()
head, rest = template.split('<main><article>')
_, foot = rest.split('<h2>Sparewise does this safely</h2>')
head = head.replace('Docker is using too much disk space on Windows | Sparewise',
                    'Every folder Sparewise knows, and what it does with each | Sparewise')
head = head.replace("Why Docker Desktop's disk keeps growing on Windows, how to reclaim the space by hand, and how Sparewise does it safely.",
                    'The full list of developer, AI and Windows folders Sparewise recognises: what each is, whether it is safe to clear, and why.')

GROUPS = [('PackageCache', 'Package and build caches'), ('IdeCache', 'Editors, browsers and tools'),
          ('AiModels', 'AI models'), ('Containers', 'Containers and virtual disks')]

def verdict(r):
    if r['Offered']:
        return '<strong style="color:var(--good)">Offered: rebuilds by itself</strong>'
    if r['Reason'] and 'must stay' in r['Reason']:
        return '<strong>Only old files, with its own command</strong>'
    return '<strong>Reported only, never removed by Sparewise</strong>'

def e(s): return html.escape(s or '')

offered = sum(r['Offered'] for r in rows)
out = [f'''<h1>Every folder Sparewise knows</h1>
<p><strong>{len(rows)} folders</strong> on Windows. <strong>{offered}</strong> are offered for clearing, because the program that made them rebuilds them when needed. The rest are reported so you know what they are, and Sparewise never removes them.</p>
<p class="meta">This list is generated from the same rules the app uses, so it is exactly what Sparewise does. Anything it offers goes to the Recycle Bin, never deleted permanently. See also <a href="/how-it-decides/">how it decides what is safe</a>.</p>
''']
for key, title in GROUPS:
    group = sorted((r for r in rows if r['Category'] == key), key=lambda r: r['DisplayName'].lower())
    if not group: continue
    out.append(f'<h2 id="{key.lower()}">{e(title)}</h2>')
    for r in group:
        out.append(f'<h3 id="{e(r["Id"])}">{e(r["DisplayName"])}</h3>')
        out.append(f'<p><code>{e(r["PathTemplate"])}</code><br>{verdict(r)}</p>')
        if r['Plain']: out.append(f'<p>{e(r["Plain"])}</p>')
        if r['CleanupCommand']: out.append(f'<p class="meta">Its own command: <code>{e(r["CleanupCommand"])}</code></p>')
        if r['SelfCleaning']: out.append(f'<p class="meta">{e(r["SelfCleaning"])}</p>')

page = head + '<main><article>\n' + '\n'.join(out) + '\n<h2>Try it</h2>' + foot
os.makedirs(os.path.join(site, 'folders'), exist_ok=True)
open(os.path.join(site, 'folders', 'index.html'), 'w', encoding='utf-8', newline='\n').write(page)
print(len(rows), 'rows written')
