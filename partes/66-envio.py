# ─────────────── envio de relatório e feedback ───────────────
#
#   A janela manda; o motor só monta. O relatório que sai daqui é feito para melhorar o Katharos: os erros dele, o que foi
#   aplicado, o que cada otimização rendeu de verdade e como o PC está. Só entra o que está numa lista fechada (nada de portas,
#   arquivos, nomes de pastas pessoais), e tudo passa pela limpeza de dado pessoal: usuário, nome do PC, e-mail, IP, MAC, chave
#   de produto e SID viram marcadores. A pessoa vê exatamente o JSON que vai sair antes de mandar. O Python não acessa a rede.

ENVIO_ESQUEMA = 1
ENVIO_MAX_BYTES = 200_000
ENVIO_TIPOS = ('relatorio', 'feedback', 'ambos')
FEEDBACK_TIPOS = ('problema', 'ideia', 'elogio', 'outro')
SECOES_ENVIO = [
    ('sistema', 'O PC e o Windows', 'modelo, processador, placa de vídeo, memória, disco, versão e idioma do Windows, antivírus e as '
                                    'configurações do Katharos que você mudou'),
    ('erros', 'Erros do Katharos', 'erros e avisos do motor, da janela e do acompanhamento nos últimos 30 dias, e os itens que não '
                                   'ficaram como foram aplicados'),
    ('historico', 'O que foi aplicado', 'cada pacote aplicado ou desfeito, com quando e quais itens, e o que voltou sozinho depois'),
    ('eficiencia', 'O que cada otimização rendeu', 'o que cada item mudou medido antes e depois, as medidas de antes e depois de cada '
                                                   'rodada, e as suas respostas de "ajudou" e "não ajudou"'),
    ('saude', 'Saúde do PC', 'nota e achados do raio-x, drivers que travam o PC e o quanto o próprio Katharos pesa'),
    ('jogos', 'Jogos', 'sessões de jogo com FPS médio, 1% mais lento e o que limitou (só o nome do jogo)'),
]
_CHAVES_FORA = re.compile(r'serial|uuid|guid|\bsid\b|mac|ssid|wifi|wi-fi|\bip\b|endere[cç]o|usuario|usuário|user|dono|email|e-mail|'
                          r'caminho|pasta|arquivo|path|nome_pc|computer|hostname|porta', re.I)


# ── limpeza de dado pessoal ──

def _quem():
    """O que identifica esta pessoa e este PC, para trocar por marcadores (mais longo primeiro: o caminho antes do nome)."""
    trocas = []
    try:
        casa = str(Path.home())
        if len(casa) > 3:
            trocas.append((casa, '~'))
            trocas.append((casa.replace('\\', '/'), '~'))
    except Exception:
        pass
    nomes = set()
    for var in ('USERNAME', 'USER', 'LOGNAME'):
        v = os.environ.get(var)
        if v and len(v) >= 3:
            nomes.add((v, '<usuario>'))
    for var, marca in (('COMPUTERNAME', '<pc>'), ('USERDOMAIN', '<dominio>'), ('HOSTNAME', '<pc>')):
        v = os.environ.get(var)
        if v and len(v) >= 3:
            nomes.add((v, marca))
    try:   # o nome da máquina fora do Windows (sem abrir nada de rede)
        h = os.uname().nodename if hasattr(os, 'uname') else ''
        if h and len(h) >= 3:
            nomes.add((h, '<pc>'))
    except Exception:
        pass
    return trocas + sorted(nomes, key=lambda x: -len(x[0]))


_PADROES_PESSOAIS = [
    (re.compile(r'[\w.+-]+@[\w-]+(?:\.[\w-]+)+'), '<email>'),
    (re.compile(r'\bS-1-\d+(?:-\d+){2,}\b', re.I), '<sid>'),
    (re.compile(r'\b(?:[0-9A-F]{2}[:-]){5}[0-9A-F]{2}\b', re.I), '<mac>'),
    (re.compile(r'\b(?:[A-Z0-9]{5}-){4}[A-Z0-9]{5}\b'), '<chave>'),
    (re.compile(r'\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b', re.I), '<id>'),
    (re.compile(r'(?<![\w:])(?:[0-9a-f]{1,4}:){7}[0-9a-f]{1,4}(?![\w:])', re.I), '<ip>'),
    (re.compile(r'(?<![\w:])(?:[0-9a-f]{1,4}:){1,6}:(?:[0-9a-f]{1,4}(?::[0-9a-f]{1,4}){0,5})?(?![\w:])', re.I), '<ip>'),
]
# pasta de outro usuário (a desta pessoa já virou "~" antes): o nome da pasta sai
_PADROES_PASTA = [
    (re.compile(r'([A-Za-z]:[\\/](?:Users|Usuários|Documents and Settings)[\\/])[^\\/:*?"<>|\r\n]+', re.I), r'\1<usuario>'),
    (re.compile(r'(/(?:home|Users)/)[^/\s]+'), r'\1<usuario>'),
]
_IPV4 = re.compile(r'(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?![\d.])')


def _ip4(m):
    o = [int(x) for x in m.groups()]
    # versão de programa ("4.1.0.0") não é IP: só troca quando parece endereço (todos até 255 e algum de dois dígitos ou mais)
    return '<ip>' if all(x <= 255 for x in o) and any(x >= 10 for x in o) else m.group(0)


def sem_pessoal(s, trocas=None):
    """Um texto sem nada que identifique a pessoa ou o PC."""
    if not isinstance(s, str) or not s:
        return s
    for rx, para in _PADROES_PESSOAIS:   # primeiro os padrões (o e-mail inteiro some antes de o nome dentro dele ser trocado)
        s = rx.sub(para, s)
    # depois os nomes desta pessoa e deste PC, o mais longo primeiro (a pasta pessoal vira "~"; "PC-DO-JOAO" antes de "joao")
    for de, para in sorted(trocas if trocas is not None else _quem(), key=lambda x: -len(x[0])):
        s = re.sub(re.escape(de), para, s, flags=re.I) if len(de) >= 3 else s
    for rx, para in _PADROES_PASTA:
        s = rx.sub(para, s)
    return _IPV4.sub(_ip4, s)


def limpa_envio(o, trocas=None, n=300, fundo=0):
    """O objeto inteiro pronto para sair: sem chaves que costumam guardar dado pessoal, cada texto sem dado pessoal, sem cara de
    instrução (limpa) e curto. Números e booleanos passam."""
    if trocas is None:
        trocas = _quem()
    if fundo > 10:
        return None
    if isinstance(o, str):
        return limpa(sem_pessoal(o, trocas), n)
    if isinstance(o, dict):
        return {limpa(str(k), 60): limpa_envio(v, trocas, n, fundo + 1) for k, v in list(o.items())[:300]
                if not _CHAVES_FORA.search(str(k))}
    if isinstance(o, (list, tuple)):
        return [limpa_envio(v, trocas, n, fundo + 1) for v in list(o)[:400]]
    if isinstance(o, bool) or o is None:
        return o
    if isinstance(o, (int, float)):
        return round(o, 3) if isinstance(o, float) else o
    return limpa(sem_pessoal(str(o), trocas), n)


def _texto_livre(s, trocas, n=4000):
    """O texto que a pessoa escreveu: mantém as quebras de linha, tira controle e dado pessoal, corta no tamanho."""
    s = '' if s is None else str(s)
    s = re.sub('[\x00-\x09\x0b-\x1f\x7f-\x9f​-‏‪-‮⁠-⁤⁦-⁩﻿]', ' ', s)
    s = sem_pessoal(s, trocas).replace('`', "'").strip()
    s = re.sub(r'\n{3,}', '\n\n', s)
    return s if len(s) <= n else s[:n - 1] + '…'


# ── o que cada seção leva ──

_CABECA_LOG = re.compile(r'^\d\d:\d\d:\d\d @@katharos\|([^|]+)\|')
_TROCA_VERSAO = re.compile(r'^\d\d:\d\d:\d\d versão: \S+ -[>›] ([^\s,]+)')
_FIM_DA_PILHA = re.compile(r'^[A-Za-z_][\w.]*(?:Error|Exception|Exit|Interrupt|Warning)\b')
_HORA = re.compile(r'^(\d\d:\d\d:\d\d) (.*)$')
_NAO_CONTINUA = ('+', '@@', 'At ', 'Em ', 'No ', 'Na ', 'Traceback', 'File ', '~', '-', '#')


def _junta_partidas(linhas):
    """O PowerShell quebra a mensagem de erro na largura da tela, no meio da palavra ("...Unautho" e "rizedAccessException"). Cada pedaço
    entra no log como uma linha com a mesma hora: junta de volta o pedaço que continua uma linha longa do mesmo segundo."""
    out = []
    for l in linhas:
        m, a = _HORA.match(l), (_HORA.match(out[-1]) if out else None)
        if m and a and m.group(1) == a.group(1) and m.group(2).startswith('  ') and a.group(2).startswith('  '):
            ant, cont = a.group(2).strip(), m.group(2).strip()
            if len(ant) >= 60 and cont and not cont.startswith(_NAO_CONTINUA) and not ant.startswith('@@'):
                out[-1] = out[-1] + cont
                continue
        out.append(l)
    return out


def _linhas_de_erro(arq, desde, maximo=40, dia=None):
    """As linhas de erro de um registro, das mais novas para trás, desde uma data. Cada uma leva a data (a do arquivo, quando o
    registro só guarda a hora) e a versão do Katharos que a escreveu; um traceback leva a última linha (o tipo do erro) logo depois
    da primeira, para o corte de tamanho do envio não apagar justamente o que diz o que deu errado."""
    try:
        if not arq.is_file() or datetime.fromtimestamp(arq.stat().st_mtime) < desde:
            return []
        with open(arq, encoding='utf-8', errors='replace') as f:
            linhas = _junta_partidas(f.read().splitlines()[-4000:])
    except OSError:
        return []
    chave = re.compile(r'\berr(?:o|or)\b|traceback|exception|falh(?:a|ou)|n[aã]o (?:deu|abriu|ligou|conseguiu)|interno|fechou por', re.I)
    out, i, versao = [], 0, None
    while i < len(linhas):
        l = linhas[i]
        m = _CABECA_LOG.match(l) or _TROCA_VERSAO.match(l)
        if m:
            versao = m.group(1)
            i += 1
            continue
        if not chave.search(l):
            i += 1
            continue
        pilha, fim, j = [], None, i + 1
        while j < len(linhas) and j - i <= 60:
            c = linhas[j]
            if c.startswith((' ', '\t', 'Traceback', 'File')):
                if c.strip(' ~^'):   # a linha de ~~~^^^ só sublinha a de cima
                    pilha.append(c.strip())
                j += 1
                continue
            if pilha and _FIM_DA_PILHA.match(c):
                fim = c.strip()
                j += 1
            break
        cab = l if not fim else (l if len(l) <= 160 else l[:159] + '…')
        if dia and _HORA.match(cab):
            cab = f'{dia} {cab}'
        if versao:
            cab = re.sub(r'^((?:\d{4}-\d\d-\d\d )?\d\d:\d\d:\d\d)', rf'\1 v{versao}', cab, count=1)
        out.append(' ⏎ '.join([cab] + ([fim] if fim else []) + pilha[-6:]))
        i = j
    return out[-maximo:]


def _env_sistema(ctx):
    sec = rel_carrega().get('secoes') or {}
    pc = dict((sec.get('pc') or {}).get('dados') or {})
    pc.pop('admin', None)
    jogos = pc.pop('jogos', None)
    if isinstance(jogos, list):
        pc['jogos_instalados'] = len(jogos)
    e = estado()
    return {'katharos': VERSAO, 'versoes_anteriores': [v for v in (e.get('versoes') or [])][-8:] if isinstance(e.get('versoes'), list) else [],
            'pc': pc or None, 'medido_em': (sec.get('pc') or {}).get('quando'),
            'config_mudada': {k: config(k) for k in PADROES if config(k) != PADROES[k]},
            'segundo_plano': e.get('segundo_plano'), 'janelas': bool(os.environ.get('KATHAROS_JANELA')) or None,
            'python': sys.version.split()[0], 'windows': WINDOWS, **_auto_diagnostico(ctx, e)}


def _auto_diagnostico(ctx, e):
    """O que o próprio Katharos consegue ver de errado nele mesmo, para quem lê o relatório não precisar adivinhar: tarefas agendadas
    quebradas, histórico parado, segundo plano ligado mas sem ler, FPS sem permissão. Nada disso abre processo de jogo."""
    out, problemas = {}, []
    try:
        tk = confere_tarefas(ctx)
        out['tarefas'] = [{'nome': x['nome'], 'estado': x['estado'], 'python': Path(x['exe']).name if x['exe'] else '',
                           'python_da_loja': 'windowsapps' in x['exe'].lower(), 'ultima': x['ultima'], 'resultado': x['resultado'],
                           'problema': x['problema']} for x in tk]
        problemas += [f'tarefa "{x["nome"]}": {x["problema"]}' for x in tk if x['problema']]
    except Exception as ex:
        out['tarefas'] = f'não li: {type(ex).__name__}'
    out['manut_ultima'] = e.get('manut_ultima')
    try:
        am = le_metricas()
        ult = am[-1]['_dt'] if am else None
        out['historico_ultima_medida'] = ult.isoformat(timespec='minutes') if ult else None
        if not ult or (datetime.now() - ult).days >= 3:
            problemas.append('histórico sem medida nova há 3 dias ou mais')
    except Exception:
        pass
    try:
        ag = CASA / 'agora.json'
        idade = (time.time() - ag.stat().st_mtime) / 60 if ag.is_file() else None
        out['segundo_plano_leu_ha_min'] = round(idade) if idade is not None else None
        if e.get('segundo_plano') == 'sim' and (idade is None or idade > 15):
            problemas.append('segundo plano ligado, mas sem leitura nos últimos 15 min (parado ou não abriu)')
    except OSError:
        pass
    try:
        log = (CASA / 'segundo-plano.log').read_text(encoding='utf-8', errors='replace')[-20000:] if (CASA / 'segundo-plano.log').is_file() else ''
        if re.search(r'Usu[aá]rios de log de desempenho|Performance Log Users|access denied', log, re.I):
            problemas.append('FPS sem permissão: a conta não está no grupo "Usuários de log de desempenho"')
    except OSError:
        pass
    at = e.get('autoteste')
    if isinstance(at, dict):   # o último "Conferir o Katharos" que a pessoa rodou
        out['autoteste'] = at
    out['problemas_vistos'] = problemas
    return out


def _env_erros(ctx):
    desde = datetime.now() - timedelta(days=30)
    r = rel_carrega()
    eventos = [ev for ev in (r.get('eventos') or []) if ev.get('erros') or ev.get('avisos') or ev.get('tipo') == 'nao-ficou']
    logs = sorted(pasta('logs').glob('*.log'))[-30:]
    motor = []
    # o log do motor também guarda dados e passos (@@dado, @@secao, @@feito, versão: ...) que só citam a palavra erro: não são erro
    so_registro = re.compile(r'^(?:\d{4}-\d\d-\d\d )?\d\d:\d\d:\d\d(?: v\S+)?\s+(?:@@(?:dado|secao|feito|info|plano|ok|katharos)\b|versão: )')
    # o que vem de fora (o DISM sem fonte de reparo, o instalador de um programa pelo winget) vai separado: não é defeito do Katharos
    de_fora = re.compile(r'0x800f0(?:915|906|81f)|instalador falhou com o c[oó]digo|installer failed with exit code', re.I)
    for arq in logs:
        dia = arq.stem if re.match(r'^\d{4}-\d\d-\d\d$', arq.stem) else None
        motor.extend(l for l in _linhas_de_erro(arq, desde, 60, dia) if not so_registro.match(l))
    fora = [l for l in motor if de_fora.search(l)]
    motor = [l for l in motor if not de_fora.search(l)]
    return {'eventos': eventos[-60:], 'motor': motor[-60:], 'de_fora': fora[-20:],
            'janela': _linhas_de_erro(CASA / 'interface.log', desde, 40),
            'segundo_plano': _linhas_de_erro(CASA / 'segundo-plano.log', desde, 30),
            'texto_suspeito_removido': int(r.get('suspeitos_total') or 0)}


def _turbo_no_envio(t):
    """O turbo do relatório diz se está parado: a seção guarda o plano de quando ele começou, e um turbo largado no meio aparecia como
    "concluido: false, feitas: []" para sempre (KTH-67C68B, de uma versão antiga), sem dar para saber se ainda ia continuar."""
    if not isinstance(t, dict):
        return t
    t = dict(t)
    plano = le_json(ARQ_TURBO, None)
    if isinstance(plano, dict):
        t['feitas'] = list(plano.get('feitas') or t.get('feitas') or [])
        t['concluido'] = bool(plano.get('concluido'))
        t['criado'] = plano.get('criado')
    if not t.get('concluido'):
        try:
            idade = (datetime.now() - datetime.fromisoformat(str(t.get('criado')))).days
        except (TypeError, ValueError):
            idade = None
        t['situacao'] = 'parado' if idade is None or idade > 2 else 'andando'
        t['parado_ha_dias'] = idade
    return t


def _env_historico(ctx):
    e = estado()
    pacotes = []
    for nome, reg in sorted((e.get('pacotes') or {}).items(), key=lambda kv: str((kv[1] or {}).get('quando', ''))):
        if not isinstance(reg, dict):
            continue
        pacotes.append({'pacote': nome, 'quando': reg.get('quando'), 'itens': list(reg.get('itens') or [])[:120],
                        'desfeito': bool(reg.get('revertido')), 'desfeito_em': reg.get('revertido_em')})
    sec = rel_carrega().get('secoes') or {}
    ver = (sec.get('verificacao') or {}).get('dados') or {}
    aplicacoes = [ev for ev in (rel_carrega().get('eventos') or []) if ev.get('tipo') == 'itens'][-80:]
    return {'pacotes': pacotes, 'aplicacoes': aplicacoes, 'voltaram_sozinhos': ver.get('desvios') or [],
            'manutencao': (sec.get('manutencao') or {}).get('dados'), 'turbo': _turbo_no_envio((sec.get('turbo') or {}).get('dados')),
            'ultimo_ponto': e.get('ultimo_ponto')}


def _antes_depois_que_vale(sec, dias=30):
    """O "antes e depois" guardado só vai para o relatório se passou pela conferência (5.0.1: mesma época, mesmo estado de energia) e
    tem até 30 dias. Uma tabela antiga, gravada sem conferir, ia em todo relatório para sempre (KTH-EPBZE7, 5.0.2)."""
    if not isinstance(sec, dict) or not isinstance(sec.get('dados'), dict):
        return None
    d = sec['dados']
    if 'comparavel' not in d:
        return {'linhas': [], 'comparavel': False, 'motivo': 'medida de uma versão antiga, feita sem conferir se dava para comparar'}
    try:
        if (datetime.now() - datetime.fromisoformat(str(sec.get('quando')))).days > dias:
            return {'linhas': [], 'comparavel': False, 'motivo': f'a comparação tem mais de {dias} dias'}
    except ValueError:
        return None
    return d


def _env_eficiencia(ctx):
    out = {}
    try:
        its = resumo_itens(le_provas())
        out['itens'] = [{k: r.get(k) for k in ('pacote', 'id', 'vezes', 'livre', 'ram', 'proc', 'svc', 'mudou')} for r in its[:120]]
    except Exception as ex:
        out['itens_erro'] = type(ex).__name__
    try:
        out['rodadas'] = [{'quando': r['quando'], 'pacotes': r['pacotes'], 'itens': r['itens'], 'reiniciou': r['reiniciou'],
                           'medidas': [{'o_que': rot, 'veredito': ver, 'antes': a, 'depois': b, 'unidade': un} for rot, ver, a, b, _, un in r['metricas']]}
                          for r in rodadas(le_ensaios())[:12]]
    except Exception as ex:
        out['rodadas_erro'] = type(ex).__name__
    try:
        h = api_historico(ctx, {'dias': 90}, lambda *a: None) or {}
        out['efeitos'] = h.get('efeitos') or []
        out['fora_do_normal'] = [{k: x.get(k) for k in ('dia', 'titulo', 'tipo', 'confianca')} for x in (h.get('anomalias') or [])][:10]
    except Exception as ex:
        out['efeitos_erro'] = type(ex).__name__
    try:
        s = api_sugestoes(ctx, {}, lambda *a: None) or {}
        out['previsto_e_aconteceu'] = s.get('linha_do_tempo') or []
        out['diagnosticos'] = [{k: d.get(k) for k in ('problema', 'causa', 'confianca')} for d in (s.get('diagnosticos') or [])]
    except Exception as ex:
        out['sugestoes_erro'] = type(ex).__name__
    out['respostas'] = estado().get('conselheiro_respostas') or {}
    sec = rel_carrega().get('secoes') or {}
    out['antes_depois'] = _antes_depois_que_vale(sec.get('antes_depois'))
    out['benchmark'] = (sec.get('benchmark') or {}).get('dados')
    return out


def _janela_pesa(dias=7):
    """O consumo do Katharos com a janela aberta (a janela grava uma medida por minuto, somada por dia): pico e média de 7 dias."""
    d = le_json(CASA / 'consumo-janela.json', None)
    if not isinstance(d, dict) or not isinstance(d.get('dias'), dict):
        return None
    limite = (datetime.now() - timedelta(days=dias)).strftime('%Y-%m-%d')
    vs = [v for k, v in d['dias'].items() if isinstance(k, str) and k >= limite and isinstance(v, dict)]
    try:
        n = sum(float(v.get('min') or 0) for v in vs)
        if n <= 0:
            return None
        return {'minutos': int(n), 'dias': len(vs),
                'ram_media_mb': round(sum(float(v.get('ram_soma') or 0) for v in vs) / n, 1),
                'ram_pico_mb': round(max(float(v.get('ram_pico') or 0) for v in vs), 1),
                'cpu_media_pct': round(sum(float(v.get('cpu_soma') or 0) for v in vs) / n, 2),
                'cpu_pico_pct': round(max(float(v.get('cpu_pico') or 0) for v in vs), 2)}
    except (TypeError, ValueError):
        return None


def _env_saude(ctx):
    quando, rx, _ = _raiox_guardado()
    sec = rel_carrega().get('secoes') or {}
    a = le_json(CASA / 'agora.json', None)
    sp = (a or {}).get('segundo_plano') if isinstance(a, dict) else None
    custo = (sp or {}).get('custo') if isinstance(sp, dict) else None
    lenta = None
    if isinstance(custo, dict):
        medias = [(nome, c.get('media_ms'), c.get('maior_ms')) for nome, c in custo.items()
                  if isinstance(c, dict) and isinstance(c.get('media_ms'), (int, float))]
        if medias:
            nome, media, maior = max(medias, key=lambda x: x[1])
            lenta = {'fonte': nome, 'media_ms': media, 'maior_ms': maior}
    return {'raiox': {'quando': quando, 'nota': rx.get('nota'), 'versao': rx.get('versao'),
                      'achados': [{k: x.get(k) for k in ('titulo', 'impacto', 'comando')} for x in (rx.get('achados') or [])][:30]} if quando else None,
            'travadas': (sec.get('travadas') or {}).get('dados'),
            'katharos_pesa': dict({k: sp.get(k) for k in ('ram_mb', 'cpu_pct', 'leitura_ms', 'leitura_maior_ms', 'lentas')},
                                  fonte_mais_lenta=lenta) if isinstance(sp, dict) else None,
            'ritmo_s': (a or {}).get('espera_s') if isinstance(a, dict) else None,
            'janela_pesa': _janela_pesa()}


def _env_jogos(ctx):
    s = api_sessoes(ctx, {'dias': 60}, lambda *a: None) or {}
    por = []
    for j in s.get('por_jogo') or []:
        ev = [x for x in (j.get('evolucao') or []) if x.get('fps_1low') is not None]
        por.append({'jogo': j.get('jogo'), 'sessoes': j.get('sessoes'), 'horas': j.get('horas'), 'segura': j.get('segura'),
                    '1low_primeira': ev[0].get('fps_1low') if ev else None, '1low_ultima': ev[-1].get('fps_1low') if ev else None})
    return {'resumo': s.get('resumo'), 'por_jogo': por[:20], 'comparacoes': (s.get('comparacoes') or [])[:20],
            'sessoes': [{k: x.get(k) for k in ('jogo', 'inicio', 'min', 'principal', 'fps_med', 'fps_1low', 'temp_cpu_max')}
                        for x in (s.get('sessoes') or [])][-15:]}


_COLETORES = ('sistema', 'erros', 'historico', 'eficiencia', 'saude', 'jogos')   # cada uma é a função _env_<nome>


def _id_envio():
    """Um número aleatório deste PC, só para contar PCs diferentes nos relatórios (não vem do hardware nem da pessoa)."""
    e = estado()
    v = e.get('id_envio')
    if not isinstance(v, str) or not re.match(r'^[0-9a-f]{16}$', v):
        import secrets
        v = secrets.token_hex(8)
        marca_estado('id_envio', v)
    return v


def _encolhe(o):
    """Corta pela metade toda lista longa (para caber no limite), mantendo as mais novas."""
    if isinstance(o, dict):
        return {k: _encolhe(v) for k, v in o.items()}
    if isinstance(o, list):
        return [_encolhe(v) for v in (o[-max(1, len(o) // 2):] if len(o) > 4 else o)]
    return o


def _resumo_secao(s, d):
    """Uma linha do que a parte leva, para a pessoa bater o olho antes de mandar."""
    n = lambda v: len(v) if isinstance(v, list) else 0
    if s == 'sistema':
        pc = d.get('pc') or {}
        return ', '.join(x for x in (str(pc.get('cpu') or ''), f"{pc.get('ram_gb')} GB" if pc.get('ram_gb') else '', str(pc.get('windows') or '')) if x) or 'versão do Katharos e configurações'
    if s == 'erros':
        linhas = n(d.get('motor')) + n(d.get('janela')) + n(d.get('segundo_plano'))
        return f'{n(d.get("eventos"))} avisos ou erros ao aplicar, {linhas} linhas de erro dos registros'
    if s == 'historico':
        return f'{n(d.get("pacotes"))} pacotes, {n(d.get("aplicacoes"))} aplicações, {n(d.get("voltaram_sozinhos"))} itens que voltaram sozinhos'
    if s == 'eficiencia':
        return f'{n(d.get("itens"))} itens medidos, {n(d.get("rodadas"))} rodadas antes e depois, {len(d.get("respostas") or {})} respostas suas'
    if s == 'saude':
        rx = d.get('raiox') or {}
        return (f'raio-x nota {rx.get("nota")}, {n(rx.get("achados"))} achados' if rx else 'sem raio-x') + (', custo do acompanhamento' if d.get('katharos_pesa') else '')
    if s == 'jogos':
        return f'{n(d.get("por_jogo"))} jogos, {n(d.get("sessoes"))} sessões recentes'
    return ''


def monta_envio(ctx, tipo, secoes=None, feedback=None):
    """O pacote que a janela manda, já limpo, e o resumo do que vai. Lança ErroApi se faltar algo."""
    if tipo not in ENVIO_TIPOS:
        raise ErroApi('pedido_invalido', 'tipo precisa ser relatorio, feedback ou ambos')
    trocas = _quem()
    pacote = {'esquema': ENVIO_ESQUEMA, 'tipo': tipo, 'katharos': VERSAO, 'enviado': agora_iso(), 'id_pc': _id_envio()}
    resumo = []
    if tipo in ('feedback', 'ambos'):
        f = feedback if isinstance(feedback, dict) else {}
        texto = _texto_livre(f.get('texto'), trocas)
        if len(texto) < 3:
            raise ErroApi('sem_texto', 'Escreva o que aconteceu ou o que você quer (umas palavras já bastam).')
        nota = f.get('nota')
        nota = nota if isinstance(nota, int) and not isinstance(nota, bool) and 1 <= nota <= 5 else None
        contato = limpa(str(f.get('contato') or ''), 120) or None   # escrito pela pessoa, de propósito: não é trocado
        pacote['feedback'] = {'tipo': f.get('tipo') if f.get('tipo') in FEEDBACK_TIPOS else 'outro', 'texto': texto, 'nota': nota, 'contato': contato}
        resumo.append({'titulo': 'Feedback', 'texto': f'{pacote["feedback"]["tipo"]}, {len(texto)} letras'
                       + (f', nota {nota} de 5' if nota else '') + (', com contato para resposta' if contato else '')})
    if tipo in ('relatorio', 'ambos'):
        pedidas = [s for s in (secoes if isinstance(secoes, list) else [x[0] for x in SECOES_ENVIO]) if s in _COLETORES]
        if not pedidas:
            raise ErroApi('sem_secoes', 'Escolha pelo menos uma parte do relatório.')
        rel = {}
        for s in pedidas:
            try:
                rel[s] = globals()['_env_' + s](ctx)
            except Exception as ex:   # uma parte que falha não derruba o resto: vira um aviso no próprio relatório
                LOG.escreve(f'envio: a parte {s} falhou: {traceback.format_exc()}')
                rel[s] = {'nao_coletado': type(ex).__name__}
        pacote['relatorio'] = limpa_envio(rel, trocas)
        pacote['secoes'] = pedidas
    tamanho = len(json.dumps(pacote, ensure_ascii=False).encode('utf-8'))
    for _ in range(6):
        if tamanho <= ENVIO_MAX_BYTES or 'relatorio' not in pacote:
            break
        pacote['relatorio'] = _encolhe(pacote['relatorio'])
        pacote['encurtado'] = True
        tamanho = len(json.dumps(pacote, ensure_ascii=False).encode('utf-8'))
    if 'relatorio' in pacote:
        titulos = dict((a, b) for a, b, _ in SECOES_ENVIO)
        for s in pacote['secoes']:
            d = pacote['relatorio'].get(s) or {}
            resumo.append({'titulo': titulos[s], 'texto': 'não deu para coletar' if d.get('nao_coletado') else _resumo_secao(s, d)})
    return {'pacote': pacote, 'resumo': resumo, 'bytes': tamanho,
            'json': json.dumps(pacote, ensure_ascii=False, indent=1)}


@metodo_api('envio_secoes')
def api_envio_secoes(ctx, p, ev):
    """As partes que o relatório pode levar (com o que cada uma tem) e os envios já feitos deste PC."""
    return {'secoes': [{'id': a, 'titulo': b, 'explica': c} for a, b, c in SECOES_ENVIO],
            'feedback_tipos': list(FEEDBACK_TIPOS), 'envios': list(reversed(estado().get('envios') or []))[:30]}


@metodo_api('envio_montar')
def api_envio_montar(ctx, p, ev):
    """Monta o que vai ser enviado, já limpo de dado pessoal: o pacote exato, um resumo e o JSON para a pessoa ler antes."""
    return monta_envio(ctx, p.get('tipo'), p.get('secoes'), p.get('feedback'))


@metodo_api('envio_registrar')
def api_envio_registrar(ctx, p, ev):
    """Anota um envio que deu certo (o código que o servidor devolveu), para aparecer na tela e para pedir para apagar depois."""
    codigo = str(p.get('codigo') or '')
    if not re.match(r'^KTH-[A-Z0-9]{4,12}$', codigo):
        raise ErroApi('pedido_invalido', 'código de envio inválido')
    e = estado()
    envios = [x for x in (e.get('envios') or []) if isinstance(x, dict)][-49:]
    envios.append({'codigo': codigo, 'tipo': p.get('tipo') if p.get('tipo') in ENVIO_TIPOS else 'relatorio', 'quando': agora_iso(), 'versao': VERSAO})
    e['envios'] = envios
    salva_estado(e)
    return {'envios': list(reversed(envios))[:30]}
