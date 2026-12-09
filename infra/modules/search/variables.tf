variable "resource_group_name" {
  type = string
}

variable "location" {
  type = string
}

variable "project" {
  type = string
}

variable "environment" {
  type = string
}

variable "search_sku" {
  type    = string
  default = "basic"
}

variable "tags" {
  type    = map(string)
  default = {}
}
