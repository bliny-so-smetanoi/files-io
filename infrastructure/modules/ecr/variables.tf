variable "repository_name" {
  type    = string
  default = "files-io-api"
}

variable "images_to_keep" {
  type    = number
  default = 5
}

variable "force_destroy" {
  type    = bool
  default = false
}
