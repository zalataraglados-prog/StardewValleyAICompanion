"""Prefill shared goal tokens once, branch per action and read final hidden states."""
from contextlib import ExitStack

import llama_cpp as ll
import numpy as np


class Engine:
    def __init__(self, path, layers, architecture):
        if ll.__version__ != "0.3.37":
            raise RuntimeError("Expected llama-cpp-python 0.3.37")
        ll.llama_backend_init()
        if layers and not ll.llama_supports_gpu_offload():
            raise RuntimeError("GPU backend missing")
        self.width = 12
        self.prefix = None
        with ExitStack() as stack:
            params = ll.llama_model_default_params()
            params.n_gpu_layers = layers
            params.use_mmap = True
            self.model = ll._internals.LlamaModel(path_model=str(path), params=params, verbose=False)
            stack.callback(self.model.close)
            if architecture not in ("qwen3moe", "qwen3") or self.model.metadata()["general.architecture"] != architecture:
                raise ValueError("unexpected architecture")
            self.dim = ll.llama_model_n_embd(self.model.model)
            cfg = ll.llama_context_default_params()
            cfg.embeddings = True
            cfg.pooling_type = ll.LLAMA_POOLING_TYPE_NONE
            cfg.n_seq_max = self.width + 1
            cfg.n_ctx = 2048
            cfg.n_batch = cfg.n_ubatch = 512
            cfg.n_threads = cfg.n_threads_batch = 2
            cfg.kv_unified = True
            self.ctx = ll.llama_init_from_model(self.model.model, cfg)
            if not self.ctx:
                raise RuntimeError("context unavailable")
            stack.callback(ll.llama_free, self.ctx)
            self.mem = ll.llama_get_memory(self.ctx)
            self.batch = ll.llama_batch_init(512, 0, 1)
            stack.callback(ll.llama_batch_free, self.batch)
            self.stack = stack.pop_all()

    def __enter__(self):
        return self

    def __exit__(self,*args):
        self.stack.close()

    def tokens(self,s):
        data = s.encode()
        ids = (ll.llama_token*512)()
        n = ll.llama_tokenize(self.model.vocab,data,len(data),ids,512,False,True)
        if n<=0:
            raise ValueError('empty or oversized input')
        return ids[:n]

    def encode(self,goal,actions):
        prefix = self.tokens('<|im_start|>system\nStardew Valley. Is this action worth taking now for the goal? '
            'Prefer more goal progress and lower time and resource cost. ticks=time. Answer Y or N.'
            '<|im_end|>\n<|im_start|>user\nGoal: '+goal+'\nAction:\n')
        tails = [self.tokens(a+'<|im_end|>\n<|im_start|>assistant\n') for a in actions]
        if not tails or len(prefix)>512 or any(not t or len(t)>512 for t in tails):
            raise ValueError('outside bounded input; never truncate')
        return prefix,tails

    def _forward(self,rows,start,offset,output):
        b = self.batch
        j = 0
        for seq, row in enumerate(rows,start):
            for pos, tok in enumerate(row):
                b.token[j],b.pos[j] = tok,offset+pos
                b.n_seq_id[j],b.seq_id[j][0] = 1,seq
                b.logits[j] = 1
                j += 1
        b.n_tokens = j
        if ll.llama_decode(self.ctx,b)!=0:
            self.prefix = None
            raise RuntimeError('prefill failed')
        if output:
            scores = []
            end = -1
            for row in rows:
                end += len(row)
                ptr = ll.llama_get_embeddings_ith(self.ctx,end)
                if not ptr:
                    raise RuntimeError('missing candidate vector')
                v = np.ctypeslib.as_array(ptr,shape=(self.dim,)).copy()
                if not np.isfinite(v).all() or not np.any(v):
                    raise ValueError('invalid candidate vector')
                scores.append(v)
            return scores

    def rank(self,goal,actions):
        unique = list(dict.fromkeys(actions))
        prefix,tails = self.encode(goal,unique)
        if self.prefix!=prefix:
            ll.llama_memory_clear(self.mem,True)
            self._forward([prefix],0,0,False)
            self.prefix=prefix
        scores = []
        while len(scores)<len(tails):
            group = []
            size = 0
            for tail in tails[len(scores):len(scores)+self.width]:
                if size+len(tail)>512:
                    break
                size+=len(tail)
                group.append(tail)
            for seq in range(1,len(group)+1):
                if not ll.llama_memory_seq_rm(self.mem,seq,-1,-1):
                    raise RuntimeError('unable to reset action branch')
                ll.llama_memory_seq_cp(self.mem,0,seq,0,-1)
            scores.extend(self._forward(group,1,len(prefix),True))
        lookup = dict(zip(unique,scores,strict=True))
        return [lookup[a] for a in actions]
