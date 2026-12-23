# Pictures of the settings page, to look at it without a Jellyfin at hand.
import os, sys
from playwright.sync_api import sync_playwright
out = sys.argv[1]; os.makedirs(out, exist_ok=True)
with sync_playwright() as p:
    b = p.chromium.launch()
    for name, w, h in (('desktop', 1280, 900), ('phone', 412, 900)):
        c = b.new_context(viewport={'width': w, 'height': h}); g = c.new_page(); errs = []
        g.on('pageerror', lambda e: errs.append(str(e)))
        g.goto('http://127.0.0.1:8096/web/'); g.wait_for_timeout(6000)
        if g.locator('#txtManualName').count() and not g.locator('#txtManualName').is_visible():
            g.locator('.btnManual').click()
        g.fill('#txtManualName', 'admin'); g.fill('#txtManualPassword', 'ci-only'); g.keyboard.press('Enter'); g.wait_for_timeout(5000)
        g.goto('http://127.0.0.1:8096/web/#/configurationpage?name=Stash%20Playbill'); g.wait_for_timeout(5000)
        g.screenshot(path=f'{out}/{name}-1.png')
        print(name, 'errors:', errs, 'url:', g.url)
        for d in g.locator('#PlaybillPage details > summary').all():
            if d.is_visible() and not d.evaluate('e => e.parentNode.open'): d.click()
        g.wait_for_timeout(800)
        g.locator('#pb-new').evaluate('e => e.click()')
        g.fill('#pb-q-Studios', 'site'); g.wait_for_timeout(1500); g.locator('#pb-f-Studios button').first.evaluate('e => e.click()')
        g.fill('#pb-q-Tags', 'a'); g.wait_for_timeout(1500); g.locator('#pb-f-Tags button').first.evaluate('e => e.click()'); g.wait_for_timeout(300)
        g.fill('#pb-q-Tags', 'o'); g.wait_for_timeout(1500); g.locator('#pb-f-Tags button').first.evaluate('e => e.click()'); g.wait_for_timeout(1200)
        g.fill('#pb-q-Performers', 'a'); g.wait_for_timeout(1500)
        g.locator('#pb-auto').evaluate('e => e.click()'); g.wait_for_timeout(1500)
        print(name, 'name:', g.input_value('#pb-name'), '| count:', g.inner_text('#pb-count'), '| unsaved bar:', g.locator('#pb-save').is_visible())
        # the page scrolls as a whole: make the window as tall as it is
        g.set_viewport_size({'width': w, 'height': min(6000, g.evaluate('document.documentElement.scrollHeight') + 50)}); g.wait_for_timeout(500)
        g.screenshot(path=f'{out}/{name}-2.png')
        print(name, 'wider than the screen:', g.evaluate("[...document.querySelectorAll('#PlaybillPage *')].filter(e => e.getBoundingClientRect().right > innerWidth + 1).map(e => e.tagName + '.' + e.className).slice(0,5)"))
        g.locator('#HideMen').evaluate('e => e.click()'); g.wait_for_timeout(200)
        print(name, 'save bar shows:', g.locator('#pb-save').is_visible())
        try:
            # what picking looks like in Jellyfin itself
            g.set_viewport_size({'width': w, 'height': h})
            g.goto('http://127.0.0.1:8096/web/#/details?id=' + open(f'{out}/pick.txt').read()); g.wait_for_timeout(5000)
            g.locator('.btnMoreCommands:visible').first.click(); g.wait_for_timeout(1000)
            g.locator('[data-id="editimages"]').first.click(); g.wait_for_timeout(2500)
            g.locator('.btnSearchImages, .btnBrowseAllImages').first.click(); g.wait_for_timeout(4000)
            g.screenshot(path=f'{out}/{name}-pick.png')
            print(name, 'pictures drawn:', g.evaluate("[...document.querySelectorAll('.availableImagesList .cardImageContainer')].map(e => getComputedStyle(e).backgroundImage.includes('StashPlaybill/Picture'))"))
        except Exception as e:
            print(name, 'no picture of picking:', str(e)[:300]); g.screenshot(path=f'{out}/{name}-pick.png')
        c.close()
    b.close()
