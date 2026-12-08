"""Infraestrutura de teste (MARCO 2B.10.17.4).

Garante que a raiz do repositorio esteja em ``sys.path`` para que a coleta do
pytest resolva imports do tipo ``tools.phase3a_training``. Nenhum teste e
alterado por este arquivo: ele apenas corrige o ambiente de coleta.
"""

import os
import sys

REPO_ROOT = os.path.dirname(os.path.abspath(__file__))
if REPO_ROOT not in sys.path:
    sys.path.insert(0, REPO_ROOT)
