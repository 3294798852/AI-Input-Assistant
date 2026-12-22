"""Run the offline component comparisons. No downloads, audio playback or microphone use."""
import argparse
import csv
import json
import logging
from pathlib import Path
import sys
from time import perf_counter_ns
import types
import wave

import numpy as np
import onnxruntime as ort
import sherpa_onnx

cases = json.loads(Path(__file__).with_name("cases.json").read_text(encoding="utf-8"))


def ranker(model):
    """Encode the left context once, then score a page of equal-length alternatives."""
    cfg = json.loads((model / 'model.json').read_text(encoding='utf-8'))
    vocab = json.loads((model / 'vocab.json').read_text(encoding='utf-8'))['tokens']
    ids = dict(zip(vocab, range(len(vocab))))
    opt = ort.SessionOptions()
    opt.intra_op_num_threads = 1
    session = ort.InferenceSession(str(model / 'lm_step.ort'), opt, providers=['CPUExecutionProvider'])
    cache_names = ['cache_k', 'cache_v', 'cache_h', 'cache_z']
    empty = [np.empty((cfg['layers'], cfg['heads'], 0, cfg['head_dim']), 'f') for _ in range(2)]
    empty += [np.empty((0, cfg['width']), 'f'), np.empty(0, 'f')]

    def encode(text):
        return [ids.get(c, cfg['unk']) for c in text]

    def prep(left):
        prefix = [cfg['bos']] + encode(left[-cfg['context_chars']:])
        length = len(prefix)
        _, *state = session.run(None, dict(zip(cache_names, empty)) | {
            'nodes': np.array(prefix, 'int64'), 'positions': np.arange(length, dtype='int64'),
            'visible': np.tri(length, dtype=bool), 'candidates': np.array([[cfg['bos']]], 'int64'),
            'steps': np.array([[0]], 'int64'), 'lengths': np.array([1], 'int64')})
        return length, dict(zip(cache_names, state))

    blank = prep('')
    def rank(left, choices):
        length, state = prep(left) if left else blank
        paths = [tuple(encode(c)) for c in choices]
        nodes = {}
        steps = []
        for path in paths:
            step = [length - 1]
            for k in range(1, len(path)):
                step.append(nodes.setdefault(path[:k], length + len(nodes)))
            steps.append(step)
        # A node sees the left context and just its own ancestors, including itself.
        visible = np.zeros((len(nodes), length + len(nodes)), dtype=bool)
        visible[:, :length] = True
        for node, index in nodes.items():
            for k in range(1, len(node)+1):
                visible[index-length, nodes[node[:k]]] = True
        tick = perf_counter_ns()
        scores, = session.run(['scores'], state | {
            'nodes': np.array([p[-1] for p in nodes], 'int64'),
            'positions': np.array([length + len(p) - 1 for p in nodes], 'int64'),
            'visible': visible, 'candidates': np.array(paths, 'int64'), 'steps': np.array(steps, 'int64'),
            'lengths': np.array([len(c) for c in choices], 'int64')})
        elapsed = (perf_counter_ns() - tick) / 1e6
        assert np.isfinite(scores).all()
        return [choices[i] for i in np.argsort(-scores, kind='stable')], elapsed
    return rank


def pinyin(rank):

    rows = []
    for spelling, choices, prompts in cases['pinyin']:
        blank, _ = rank('', choices)
        for target, left in zip(choices, prompts, strict=True):
            rows.append(dict(pinyin=spelling, left=left, target=target, blank=blank, context=rank(left, choices)[0]))
    return rows


def left_text(sample):
    # Match MSIME's 80-character joint window with 16-character truncation steps.
    text = sample['context']
    available = 79 - max(map(len, sample['candidates']))
    if len(text) > available:
        text = text[-(available // 16 * 16):]
    return text[-64:]


def pool(rank, path):
    rows = []
    blank_cache = {}
    for line in path.read_text(encoding='utf-8').splitlines():
        sample = json.loads(line)
        left, gold, options = left_text(sample), sample['gold'], tuple(sample['candidates'])
        if options not in blank_cache:
            blank_cache[options] = rank('', options)
        without, time0 = blank_cache[options]
        with_left, time1 = rank(left, options) if left else (without, time0)
        rows.append(dict(id=sample['id'], subset=sample['level'] + '/' + sample['style'],
                         has_context=int(bool(left)), engine=options.index(gold)+1,
                         blank=without.index(gold)+1, context=with_left.index(gold)+1,
                         score_ms=round(time1, 4)))
    return rows


def summarize(rows, detail):
    with detail.open('x', encoding='utf-8', newline='') as out:
        writer = csv.DictWriter(out, fieldnames=rows[0].keys())
        writer.writeheader()
        writer.writerows(rows)
    def stats(group):
        counts = {k: sum(r[k]==1 for r in group) for k in ['engine','blank','context']}
        return dict(n=len(group), **counts, top3=sum(r['context']<=3 for r in group),
                    gained=sum(r['engine']>1 and r['context']==1 for r in group),
                    lost=sum(r['engine']==1 and r['context']>1 for r in group),
                    blank_gained=sum(r['blank']>1 and r['context']==1 for r in group),
                    blank_lost=sum(r['blank']==1 and r['context']>1 for r in group))
    result = {'all':stats(rows), 'left': stats([r for r in rows if r['has_context']]),
              'empty':stats([r for r in rows if not r['has_context']])}
    for group in sorted({r['subset'] for r in rows}):
        result[group] = stats([r for r in rows if r['subset']==group])
    result['score_ms_p50_p95_left'] = np.percentile([r['score_ms'] for r in rows if r['has_context']], [50,95]).tolist()
    return result


def voice(asr, audio, caps):
    # Load just the five hotword modules. Do not start CapsWriter's tray, file watcher or microphone.
    pkg = types.ModuleType('cw_hotword')
    pkg.__path__ = [str(caps / 'core/client/hotword')]
    pkg.logger = logging.getLogger('offline_probe')
    sys.modules[pkg.__name__] = pkg
    from cw_hotword.hot_phoneme import PhonemeCorrector
    words = '\n'.join(case[0] for case in cases['voice'])
    def corrector(threshold):
        engine = PhonemeCorrector(threshold=threshold, similar_threshold=0.60)
        if engine.update_hotwords(words) != len(cases['voice']):
            raise ValueError('Unexpected term list')
        return engine
    strict = corrector(1.00)
    hotfile = audio / 'terms.txt'
    hotfile.write_text(words + '\n', encoding='utf-8')
    model = {key: str(asr / f'{key}-epoch-99-avg-1.int8.onnx') for key in ['encoder', 'decoder', 'joiner']}
    def recognizer(score):
        return sherpa_onnx.OnlineRecognizer.from_transducer(
            tokens=str(asr / 'tokens.txt'), **model, num_threads=1, provider='cpu',
            modeling_unit='cjkchar', decoding_method='modified_beam_search',
            max_active_paths=4, hotwords_score=score or 1.5, hotwords_file=str(hotfile) if score else '')
    engine = corrector(0.85)
    plain, biased = recognizer(0), recognizer(1.5)
    medium, high = recognizer(3.0), recognizer(5.0)

    def decode(rec, samples):
        stream = rec.create_stream()
        for i in range(0, len(samples), 1600):
            stream.accept_waveform(16000, samples[i:i+1600])
            while rec.is_ready(stream):
                rec.decode_stream(stream)
        stream.input_finished()
        while rec.is_ready(stream):
            rec.decode_stream(stream)
        return rec.get_result(stream).strip()

    rows = []
    for n, (term, common, special, ordinary) in enumerate(cases['voice'], 1):
        for i, sentence in enumerate([special, ordinary]):
            with wave.open(str(audio / f'v{n:02}-{i}.wav')) as f:
                assert (f.getnchannels(), f.getsampwidth(), f.getframerate()) == (1, 2, 16000)
                pcm = np.frombuffer(f.readframes(f.getnframes()), '<i2').astype('float32') / 32768
            pcm = np.pad(pcm, (0, 8000))
            intended = sentence if i else sentence.replace(common, term)
            base = decode(plain, pcm)
            row = dict(group='普通词' if i else '专名', target=common if i else term,
                       intended=intended, plain=base, bias=decode(biased, pcm),
                       post=engine.correct(base, k=10).text)
            row.update(bias3=decode(medium, pcm), bias5=decode(high, pcm),
                       strict=strict.correct(row['plain'], k=10).text)
            rows.append(row)
    return rows


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('assets', type=Path, help='directory with model, asr and samples subfolders')
    parser.add_argument('caps', type=Path, help='path to CapsWriter-Offline checkout')
    parser.add_argument('result', type=Path, help='new JSON file for the observations')
    args = parser.parse_args()
    rank = ranker(args.assets / 'model')
    typed = pinyin(rank)
    public = summarize(pool(rank, args.assets / 'model/pool.jsonl'), args.result.with_suffix('.csv'))
    spoken = voice(args.assets / 'asr', args.assets / 'samples', args.caps)
    data = dict(pinyin=typed, voice=spoken, pool=public)
    with args.result.open('x', encoding='utf-8') as file:
        json.dump(data, file, ensure_ascii=False, indent=2)
    for method in ['blank', 'context']:
        print(method, sum(r[method][0] == r['target'] for r in typed), '/', len(typed))
    for group in ['专名', '普通词']:
        rows = [r for r in spoken if r['group'] == group]
        for method in ['plain', 'bias', 'bias3', 'bias5', 'post', 'strict']:
            print(group, method, sum(r['target'] in r[method] for r in rows), '/', len(rows))


if __name__ == '__main__':
    main()
