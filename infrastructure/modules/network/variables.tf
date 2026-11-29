variable "name" {
  type        = string
  description = "Name prefix, e.g. files-io-dev."
}
variable "vpc_cidr" {
  type    = string
  default = "10.0.0.0/16"
}
variable "public_subnet_cidr" {
  type    = string
  default = "10.0.1.0/24"
}
variable "availability_zone" {
  type        = string
  default     = "eu-central-1a"
  description = "Must offer t4g instances."
}
