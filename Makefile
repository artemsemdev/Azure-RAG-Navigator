UV ?= uv
EVAL_SPLIT ?= test
EVAL_PREFIX ?= $(shell git rev-parse --short HEAD)
EVAL_OPTIONS ?=
EVAL_ABLATION ?=

.PHONY: eval
eval:
ifneq ($(strip $(EVAL_ABLATION)),)
	$(UV) run --project agent --locked python -m evals.ablation $(EVAL_ABLATION)
else
	$(UV) run --project agent --locked python -m evals.sync_dataset
	$(UV) run --project agent --locked python -m evals.run_experiment --target baseline --split $(EVAL_SPLIT) --prefix $(EVAL_PREFIX) --output evals/results/$(EVAL_PREFIX)-baseline.json $(EVAL_OPTIONS)
	$(UV) run --project agent --locked python -m evals.run_experiment --target agentic --split $(EVAL_SPLIT) --prefix $(EVAL_PREFIX) --output evals/results/$(EVAL_PREFIX)-agentic.json $(EVAL_OPTIONS)
endif
