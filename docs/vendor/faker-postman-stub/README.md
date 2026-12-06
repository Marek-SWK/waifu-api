# postman-collection Faker stub

postman-collection imports @faker-js/faker/locale/en and references Faker 5 APIs while loading its dynamic-variable table. The Docusaurus docs build does not evaluate Postman dynamic variables. This local no-op package replaces the vulnerable transitive Faker implementation without changing docs output.

Remove the override when postman-collection releases a compatible patched Faker dependency, or if the docs begin evaluating Postman dynamic variables.
