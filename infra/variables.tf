variable "project" {
  description = "Project name used in resource naming"
  type        = string
  default     = "ragnavigator"
}

variable "environment" {
  description = "Deployment environment (dev, staging, prod)"
  type        = string
  default     = "dev"

  validation {
    condition     = contains(["dev", "staging", "prod"], var.environment)
    error_message = "Environment must be dev, staging, or prod."
  }
}

variable "location" {
  description = "Azure region for all resources"
  type        = string
  default     = "swedencentral"
}

# --- OpenAI ---

variable "chat_model_name" {
  description = "Azure OpenAI chat model deployment name"
  type        = string
  default     = "gpt-4o"
}

variable "chat_model_version" {
  description = "Azure OpenAI chat model version"
  type        = string
  default     = "2024-11-20"
}

variable "embedding_model_name" {
  description = "Azure OpenAI embedding model deployment name"
  type        = string
  default     = "text-embedding-3-small"
}

variable "embedding_model_version" {
  description = "Azure OpenAI embedding model version"
  type        = string
  default     = "1"
}

variable "embedding_dimensions" {
  description = "Embedding vector dimensions; must match the application search index schema"
  type        = number
  default     = 1536
}

# --- AI Search ---

variable "search_sku" {
  description = "SKU for Azure AI Search (free, basic, standard, etc.)"
  type        = string
  default     = "basic"
}

variable "search_index_name" {
  description = "Name of the search index"
  type        = string
  default     = "rag-navigator-index"
}

variable "log_analytics_workspace_id" {
  description = "Optional Log Analytics workspace resource ID for diagnostic settings"
  type        = string
  default     = null
}


variable "release_image_digests" {
  description = "Immutable SHA-256 digests of the verified release images mirrored into the target registry."
  type = object({
    web       = string
    agent     = string
    knowledge = string
  })

  validation {
    condition     = alltrue([for digest in values(var.release_image_digests) : can(regex("^sha256:[0-9a-f]{64}$", digest))])
    error_message = "All release images must be pinned by SHA-256 digest."
  }
}
