run "only_namespaced_identification_keys" {
  command = plan
  assert {
    condition = output.by_environment == {
      for key, label in { dev = "development", test = "test", prod = "production", dev-isolated = "development-isolated", shared = "shared" } :
      key => {
        "recruiterreply:application-id"   = "recruiterreply"
        "recruiterreply:environment-type" = label
      }
    }
    error_message = "Keep all five workloads distinct and never redefine existing access-control keys."
  }
}
