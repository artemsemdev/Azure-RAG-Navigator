output "resource_group_name" {
  value = azurerm_resource_group.main.name
}

output "openai_endpoint" {
  value = module.openai.endpoint
}

output "search_endpoint" {
  value = module.search.endpoint
}

output "web_url" {
  value = "https://${one(azurerm_container_app.target["web"].ingress).fqdn}"
}
