import asyncio
import json
import logging
from collections.abc import AsyncIterator
from contextlib import asynccontextmanager

from fastapi import FastAPI
from opentelemetry import trace
from opentelemetry.exporter.otlp.proto.http.trace_exporter import OTLPSpanExporter
from opentelemetry.instrumentation.fastapi import FastAPIInstrumentor
from opentelemetry.sdk.resources import Resource
from opentelemetry.sdk.trace import TracerProvider
from opentelemetry.sdk.trace.export import BatchSpanProcessor

from rag_agent.api.endpoints import configure_api
from rag_agent.api.feedback import Feedback
from rag_agent.api.runs import RunRegistry
from rag_agent.api.threads import open_thread_store
from rag_agent.graph.build import build_agent_graph
from rag_agent.models import create_models
from rag_agent.prompts.answer import resolve_prompt
from rag_agent.settings import Settings
from rag_agent.tools.knowledge import KnowledgeTools
from rag_agent.tracing import RunTracing


class JsonFormatter(logging.Formatter):
    def format(self, record: logging.LogRecord) -> str:
        payload = {
            "level": record.levelname,
            "logger": record.name,
            "message": record.getMessage(),
            "timestamp": self.formatTime(record),
        }
        security_event = getattr(record, "security.event", None)
        if isinstance(security_event, str):
            payload["security.event"] = security_event
            span = trace.get_current_span().get_span_context()
            if span.is_valid:
                payload["trace_id"] = f"{span.trace_id:032x}"
        return json.dumps(payload)


def create_app(settings: Settings | None = None) -> FastAPI:
    config = settings or Settings()
    provider = None
    if config.otel_exporter_otlp_endpoint:
        provider = TracerProvider(
            resource=Resource.create({"service.name": config.otel_service_name})
        )
        provider.add_span_processor(
            BatchSpanProcessor(
                OTLPSpanExporter(
                    endpoint=f"{str(config.otel_exporter_otlp_endpoint).rstrip('/')}/v1/traces"
                )
            )
        )

    @asynccontextmanager
    async def lifespan(app: FastAPI) -> AsyncIterator[None]:
        knowledge = await KnowledgeTools.connect(config) if config.knowledge_endpoint else None

        logger = logging.getLogger("rag_agent")
        handler = logging.StreamHandler()
        handler.setFormatter(JsonFormatter())
        logger.addHandler(handler)
        logger.setLevel(logging.INFO)
        logger.propagate = False
        logger.info("Agent is ready (%s)", config.ragnav_mode)
        try:
            connection = config.checkpoints_connection
            async with open_thread_store(
                connection.get_secret_value() if connection else None,
                demo_threads=config.ragnav_mode == "offline" and config.agent_demo_threads,
            ) as (threads, checkpointer):
                app.state.threads = threads
                app.state.checkpointer = checkpointer
                app.state.runs = RunRegistry(
                    max_active=config.agent_local_max_active_runs
                    if config.ragnav_mode == "local"
                    else None
                )
                tracing = RunTracing.configure(config)
                app.state.tracing = tracing
                app.state.feedback = Feedback(tracing) if tracing else None
                if knowledge is not None:
                    models = app.state.models
                    answer_prompt = await asyncio.to_thread(
                        resolve_prompt,
                        tracing.client if tracing else None,
                        config.langfuse_prompt_label,
                        config.langfuse_prompt_version,
                    )
                    app.state.graph = build_agent_graph(
                        knowledge,
                        models.reasoning,
                        models.fast,
                        checkpointer=checkpointer,
                        route_queries=True,
                        node_timeout=config.agent_node_timeout_seconds,
                        plan_queries=config.agent_query_planning,
                        paraphrase=config.agent_query_paraphrase,
                        hyde=config.agent_query_hyde,
                        top=config.agent_query_top_k,
                        context_budget=config.agent_context_budget
                        if config.agent_context_engineering
                        else None,
                        context_per_source=config.agent_context_per_source,
                        context_expand=config.agent_context_expand,
                        context_compress=config.agent_context_compress,
                        answer_prompt=answer_prompt,
                    )
                try:
                    yield
                finally:
                    await app.state.runs.close()
        finally:
            logger.removeHandler(handler)
            if provider is not None:
                provider.shutdown()

    application = FastAPI(title="RAG Navigator Agent", lifespan=lifespan)
    application.state.models = create_models(config)
    application.state.settings = config
    configure_api(application)

    @application.get("/health")
    async def health() -> dict[str, str]:
        return {"status": "healthy"}

    if provider is not None:
        FastAPIInstrumentor.instrument_app(application, tracer_provider=provider)
    return application


app = create_app()
