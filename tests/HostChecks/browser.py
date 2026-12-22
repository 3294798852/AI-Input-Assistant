"""Run only against a disposable Chromium profile with an in-memory test page."""
from pathlib import Path
import argparse
import subprocess
from playwright.sync_api import sync_playwright

parser = argparse.ArgumentParser()
parser.add_argument('--configuration', default='Debug')
parser.add_argument('--channel', default='chrome')
args = parser.parse_args()
host = Path(__file__).parent / 'bin' / args.configuration / 'net10.0-windows' / 'InputAssistant.HostChecks.dll'
with sync_playwright() as pw:
    browser = pw.chromium.launch(channel=args.channel, headless=False,
        args=['--force-renderer-accessibility', '--window-size=680,450', '--disable-background-networking'])
    try:
        page = browser.new_page(viewport={'width': 660, 'height': 380}, offline=True)
        page.set_content('''<meta charset="UTF-8"><title>InputAssistant 临时测试</title>
        <h2>输入框定位测试</h2>
        <input id="first" value="蓝图和蓝图"><input id="second" value="蓝图和蓝图">
        <textarea>蓝图和蓝图</textarea><div contenteditable="true" role="textbox">蓝图和蓝图</div>''')
        page.bring_to_front()
        print('Host', args.channel, browser.version)
        for field in ['#first', '#second', 'textarea', '[contenteditable]']:
            item = page.locator(field)
            item.click()
            item.evaluate('''e => {
              e.focus();
              if (e.setSelectionRange) e.setSelectionRange(3,5);
              else getSelection().setBaseAndExtent(e.firstChild,3,e.firstChild,5);
            }''')
            print('Control', field, flush=True)
            subprocess.run(['dotnet', str(host), 'probe'], check=True, timeout=12)
    finally:
        browser.close()
