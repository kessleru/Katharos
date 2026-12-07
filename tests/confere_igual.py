"""No Windows de verdade (CI): a conferência em Python (5.1.0) tem de dar o MESMO resultado que o PowerShell, item por item.
Uso: python tests/confere_igual.py   (sai com 1 se algum item divergir)"""
import importlib.util
import json
import sys
import time
from pathlib import Path

RAIZ = Path(__file__).resolve().parent.parent
sys.argv = ['katharos']
spec = importlib.util.spec_from_file_location('katharos', RAIZ / 'programa' / 'katharos.py')
k = importlib.util.module_from_spec(spec)
spec.loader.exec_module(k)

ctx = k.Ctx(k._defaults(k.monta_parser().parse_args([])), k.Terminal(True, True, consulta_fundo=False))
ctx.perfil = k.perfil_pc(ctx)
itens = []
for nome, pac in k.PACOTES.items():
    if nome in k.PACOTES_RECORRENTES:
        continue
    for it in [x for x in (pac.itens(ctx) or []) if x]:
        if it.definitivo and k._passos_python(it.ps):
            it.pacote = nome
            itens.append(it)
t0 = time.time()
py = k._confere_python(itens)
t_py = time.time() - t0
t0 = time.time()
ps = k._confere_ps(ctx, [i for i in itens if i.id in py])
t_ps = time.time() - t0
dif = [(i.pacote, i.id, py[i.id], ps.get(i.id)) for i in itens if i.id in py and ps.get(i.id) is not None and py[i.id] != ps.get(i.id)]
print(f'itens que o Python sabe ler: {len(itens)}; conferidos pelo Python: {len(py)} (o resto ficou com o PowerShell)')
print(f'tempo: Python {t_py:.2f} s, PowerShell {t_ps:.2f} s')
print(f'"já está assim" segundo o Python: {sum(1 for v in py.values() if v)}; divergências: {len(dif)}')
for d in dif:
    print('  DIVERGE', json.dumps(d, ensure_ascii=False))
sys.exit(1 if dif else 0)
