# Select by actual workload, not the legacy Environment tag or Terraform root.
output "by_environment" {
  value = {
    for key, environment in {
      dev          = "development"
      test         = "test"
      prod         = "production"
      dev-isolated = "development-isolated"
      shared       = "shared"
      } : key => {
      "recruiterreply:application-id"   = "recruiterreply"
      "recruiterreply:environment-type" = environment
    }
  }
}
