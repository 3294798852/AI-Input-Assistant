"""Run only against a disposable Chromium profile with an in-memory test page."""
from pathlib import Path
import argparse
import subprocess
import locale
from playwright.sync_api import sync_playwright

parser = argparse.ArgumentParser()
parser.add_argument('--configuration', default='Debug')
parser.add_argument('--channel', default='chrome')
parser.add_argument('--commit', action='store_true')
parser.add_argument('--field')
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
        page.wait_for_function("()=>document.readyState==='complete' && document.fonts.status==='loaded'")
        page.bring_to_front()
        print('Host', args.channel, browser.version)
        for field in ['#first', '#second', 'textarea', '[contenteditable]']:
            if args.field and args.field!=field:
                continue
            item = page.locator(field)
            item.click()
            item.evaluate('''e => {
              e.focus();
              if (e.setSelectionRange) e.setSelectionRange(3,5);
              else getSelection().setBaseAndExtent(e.firstChild,3,e.firstChild,5);
            }''')
            print('Control', field, item.evaluate("e=>[document.hasFocus(),e===document.activeElement,e.selectionStart,e.selectionEnd]"), flush=True)
            item.evaluate("e => { window.samples=[];e.oninput=()=>samples.push(e.value??e.textContent) }")
            page.wait_for_function("()=>document.hasFocus() && getSelection().toString()==='蓝图'", timeout=2500)
            command = ['dotnet', str(host), 'probe']
            if args.commit:
                command.append('commit')
            test = subprocess.run(command, timeout=15, capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
            print('Probe exit',test.returncode, test.stdout.decode(locale.getencoding(),'replace'), test.stderr.decode(locale.getencoding(),'replace'))
            if test.returncode == 4 or not page.evaluate('document.hasFocus()'):
                raise RuntimeError("Synthetic host lost foreground. No write attempted.")
            test.check_returncode()
            if args.commit:
                changes = page.evaluate("samples")
                complete = [s for s in changes if len(s) >= 5]
                print("Events",len(changes), "complete edits", complete)
                assert complete == ['蓝图和蓝途', '蓝图和蓝图']
                assert page.locator("input,textarea,div").evaluate_all("xs=>xs.every(e=>(e.value??e.textContent)==='蓝图和蓝图')")
    finally:
        browser.close()
